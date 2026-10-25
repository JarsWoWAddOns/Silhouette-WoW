using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Silhouette.Core;

public sealed class Manifest
{
    public string App { get; set; } = "Silhouette";
    public int FormatVersion { get; set; } = 1;
    public string Flavor { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime Created { get; set; }
    public string Machine { get; set; } = "";
    public List<Category> Categories { get; set; } = [];
    public Dictionary<Category, CategoryStats> Stats { get; set; } = [];

    [JsonIgnore] public long TotalBytes => Stats.Values.Sum(s => s.Bytes);
}

public sealed record ProfileInfo(string Name, string Path, Manifest Manifest)
{
    public bool IsBackup => Name.StartsWith(ProfileStore.BackupPrefix, StringComparison.OrdinalIgnoreCase);
}

// layout: <root>\<flavor>\<profile>\manifest.json + files\<same paths as under _retail_>
public sealed class ProfileStore(string root)
{
    public const string BackupPrefix = "_backup-";
    public const int BackupsToKeep = 10;
    const string TmpPrefix = ".tmp-";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public string Root { get; } = root;

    public string FlavorDir(string key) => Path.Combine(Root, key);
    public string ProfileDir(string key, string name) => Path.Combine(FlavorDir(key), name);
    public bool Exists(string key, string name) => File.Exists(Path.Combine(ProfileDir(key, name), "manifest.json"));

    public static string SanitizeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(name.Trim().Select(c => bad.Contains(c) ? '_' : c).ToArray());
        return clean.Trim(' ', '.');
    }

    public List<ProfileInfo> List(string key)
    {
        var dir = FlavorDir(key);
        if (!Directory.Exists(dir)) return [];
        var all = new List<ProfileInfo>();
        foreach (var d in Directory.EnumerateDirectories(dir))
        {
            var name = Path.GetFileName(d);
            if (name.StartsWith(TmpPrefix)) continue;
            if (ReadManifest(d) is { } m) all.Add(new ProfileInfo(name, d, m));
        }
        return all.Where(p => !p.IsBackup).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Concat(all.Where(p => p.IsBackup).OrderByDescending(p => p.Name))
            .ToList();
    }

    public string? GetActive(string key)
    {
        var f = Path.Combine(FlavorDir(key), "active.json");
        if (!File.Exists(f)) return null;
        try { return JsonSerializer.Deserialize<ActiveMarker>(File.ReadAllText(f))?.Name; }
        catch (JsonException) { return null; }
    }

    void SetActive(string key, string name)
    {
        Directory.CreateDirectory(FlavorDir(key));
        File.WriteAllText(Path.Combine(FlavorDir(key), "active.json"),
            JsonSerializer.Serialize(new ActiveMarker { Name = name, Applied = DateTime.Now }, Json));
    }

    sealed class ActiveMarker
    {
        public string Name { get; set; } = "";
        public DateTime Applied { get; set; }
    }

    // snapshot the live install into a named profile
    public ProfileInfo Save(Flavor flavor, string name, IReadOnlyCollection<Category> cats, IProgress<string>? progress = null, bool markActive = true)
    {
        var safe = SanitizeName(name);
        if (safe.Length == 0) throw new ArgumentException("Profile name is empty.");
        if (cats.Count == 0) throw new InvalidOperationException("Nothing selected to save.");

        progress?.Report($"Scanning {flavor.DisplayName}...");
        var state = LiveScanner.Scan(flavor.Path, includeAddonInfo: false);
        Directory.CreateDirectory(FlavorDir(flavor.Key));
        var tmp = Path.Combine(FlavorDir(flavor.Key), TmpPrefix + Guid.NewGuid().ToString("N"));
        var manifest = NewManifest(flavor.Key, safe);

        try
        {
            foreach (var cat in FileClassifier.All.Where(cats.Contains))
            {
                var st = new CategoryStats();
                foreach (var rel in state.Files[cat])
                {
                    var dst = Path.Combine(tmp, "files", rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.Copy(Path.Combine(flavor.Path, rel), dst, true);
                    st.Files++;
                    st.Bytes += new FileInfo(dst).Length;
                    if (st.Files % 500 == 0) progress?.Report($"Saving {FileClassifier.Label(cat)}: {st.Files} files");
                }
                manifest.Categories.Add(cat);
                manifest.Stats[cat] = st;
                Log.Trace($"saved {cat}: {st.Files} files, {st.Bytes} bytes");
            }
            WriteManifest(tmp, manifest);

            var final = ProfileDir(flavor.Key, safe);
            if (Directory.Exists(final)) Directory.Delete(final, true);
            Directory.Move(tmp, final);
            if (markActive && !safe.StartsWith(BackupPrefix)) SetActive(flavor.Key, safe);
            Log.Info($"Saved profile '{safe}' for {flavor.DisplayName} ({string.Join(", ", manifest.Categories.Select(FileClassifier.Label))}, {LiveScanner.FormatBytes(manifest.TotalBytes)})");
            return new ProfileInfo(safe, final, manifest);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    // swap: back up whats live, then write the profile over it. returns the backup name
    public string Apply(Flavor flavor, string name, IReadOnlyCollection<Category> cats, IProgress<string>? progress = null)
    {
        if (WowInstall.RunningIn(flavor.Path) is { } running)
            throw new InvalidOperationException($"Close WoW first, {running} is running from {flavor.Path}.");

        var dir = ProfileDir(flavor.Key, name);
        var manifest = ReadManifest(dir) ?? throw new InvalidOperationException($"Profile '{name}' not found.");
        var toApply = FileClassifier.All.Where(c => cats.Contains(c) && manifest.Categories.Contains(c)).ToList();
        if (toApply.Count == 0)
            throw new InvalidOperationException("The profile doesn't contain any of the checked categories.");

        // unique so swapping back to a backup in the same second cant clobber it
        var backup = UniqueName(flavor.Key, BackupPrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        progress?.Report("Backing up current state...");
        Save(flavor, backup, toApply, progress, markActive: false);
        PruneBackups(flavor.Key);

        var filesRoot = Path.Combine(dir, "files");
        var byCat = Directory.Exists(filesRoot)
            ? LiveScanner.Walk(filesRoot)
                .Select(f => Path.GetRelativePath(filesRoot, f).Replace('\\', '/'))
                .GroupBy(rel => FileClassifier.Classify(rel))
                .Where(g => g.Key != null)
                .ToDictionary(g => g.Key!.Value, g => g.ToList())
            : [];

        foreach (var cat in toApply)
        {
            // addon folder is mirrored, everything in WTF is overlaid so other chars keep their stuff
            if (cat == Category.Addons) ClearAddonsFolder(flavor.Path);
            var files = byCat.TryGetValue(cat, out var l) ? l : [];
            int n = 0;
            foreach (var rel in files)
            {
                CopyOver(Path.Combine(filesRoot, rel), Path.Combine(flavor.Path, rel));
                if (++n % 500 == 0) progress?.Report($"Applying {FileClassifier.Label(cat)}: {n}/{files.Count}");
            }
            Log.Info($"Applied {FileClassifier.Label(cat)}: {files.Count} files");
        }

        SetActive(flavor.Key, name);
        Log.Info($"Swapped {flavor.DisplayName} to '{name}'. Previous state saved as '{backup}'.");
        return backup;
    }

    public void Export(Flavor flavor, IReadOnlyCollection<Category> cats, string zipPath, IProgress<string>? progress = null)
    {
        if (cats.Count == 0) throw new InvalidOperationException("Nothing selected to export.");
        progress?.Report($"Scanning {flavor.DisplayName}...");
        var state = LiveScanner.Scan(flavor.Path, includeAddonInfo: false);
        var manifest = NewManifest(flavor.Key, Path.GetFileNameWithoutExtension(zipPath));
        var tmpZip = zipPath + ".tmp";

        try
        {
            using (var fs = File.Create(tmpZip))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var cat in FileClassifier.All.Where(cats.Contains))
                {
                    var st = new CategoryStats();
                    foreach (var rel in state.Files[cat])
                    {
                        var src = Path.Combine(flavor.Path, rel);
                        zip.CreateEntryFromFile(src, "files/" + rel, CompressionLevel.Optimal);
                        st.Files++;
                        st.Bytes += new FileInfo(src).Length;
                        if (st.Files % 500 == 0) progress?.Report($"Exporting {FileClassifier.Label(cat)}: {st.Files} files");
                    }
                    manifest.Categories.Add(cat);
                    manifest.Stats[cat] = st;
                }
                using var w = zip.CreateEntry("manifest.json").Open();
                JsonSerializer.Serialize(w, manifest, Json);
            }
            File.Move(tmpZip, zipPath, true);
            Log.Info($"Exported {flavor.DisplayName} ({string.Join(", ", manifest.Categories.Select(FileClassifier.Label))}) to {zipPath}");
        }
        catch
        {
            if (File.Exists(tmpZip)) File.Delete(tmpZip);
            throw;
        }
    }

    // zip -> new saved profile under the flavor it was exported from
    public ProfileInfo Import(string zipPath, IProgress<string>? progress = null)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var me = zip.GetEntry("manifest.json") ?? throw new InvalidDataException("Not a Silhouette export (no manifest.json).");
        Manifest src;
        using (var s = me.Open())
            src = JsonSerializer.Deserialize<Manifest>(s, Json) ?? throw new InvalidDataException("manifest.json is empty.");
        if (src.App != "Silhouette") throw new InvalidDataException("Not a Silhouette export.");

        var key = SanitizeName(src.Flavor);
        if (key.Length == 0) throw new InvalidDataException("Export has no game version in its manifest.");
        var baseName = SanitizeName(string.IsNullOrWhiteSpace(src.Name) ? Path.GetFileNameWithoutExtension(zipPath) : src.Name);
        if (baseName.Length == 0 || baseName.StartsWith(BackupPrefix)) baseName = "imported";
        var name = UniqueName(key, baseName);

        Directory.CreateDirectory(FlavorDir(key));
        var tmp = Path.Combine(FlavorDir(key), TmpPrefix + Guid.NewGuid().ToString("N"));
        var filesRoot = Path.GetFullPath(Path.Combine(tmp, "files")) + Path.DirectorySeparatorChar;
        var manifest = NewManifest(key, name);
        manifest.Created = src.Created;
        manifest.Machine = src.Machine;
        manifest.Categories = FileClassifier.All.Where(src.Categories.Contains).ToList();
        foreach (var c in manifest.Categories) manifest.Stats[c] = new CategoryStats();
        int skipped = 0;

        try
        {
            progress?.Report($"Importing {Path.GetFileName(zipPath)}...");
            foreach (var entry in zip.Entries)
            {
                var full = entry.FullName.Replace('\\', '/');
                if (!full.StartsWith("files/") || full.EndsWith('/')) continue;
                var rel = full["files/".Length..];
                var cat = FileClassifier.Classify(rel);
                var dst = Path.GetFullPath(Path.Combine(tmp, "files", rel));
                // only known wow paths, and nothing that escapes the folder
                if (cat == null || !manifest.Categories.Contains(cat.Value) || !dst.StartsWith(filesRoot, StringComparison.OrdinalIgnoreCase))
                {
                    skipped++;
                    Log.Warn($"Skipped zip entry {entry.FullName}");
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                entry.ExtractToFile(dst, true);
                manifest.Stats[cat.Value].Files++;
                manifest.Stats[cat.Value].Bytes += entry.Length;
            }
            WriteManifest(tmp, manifest);
            var final = ProfileDir(key, name);
            Directory.Move(tmp, final);
            Log.Info($"Imported '{name}' for {key} from {zipPath}" + (skipped > 0 ? $" ({skipped} entries skipped)" : ""));
            return new ProfileInfo(name, final, manifest);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    public void Delete(string key, string name)
    {
        Directory.Delete(ProfileDir(key, name), true);
        if (string.Equals(GetActive(key), name, StringComparison.OrdinalIgnoreCase))
            File.Delete(Path.Combine(FlavorDir(key), "active.json"));
        Log.Info($"Deleted profile '{name}' ({key})");
    }

    void PruneBackups(string key)
    {
        foreach (var old in List(key).Where(p => p.IsBackup).Skip(BackupsToKeep))
        {
            TryDelete(old.Path);
            Log.Trace($"pruned backup {old.Name}");
        }
    }

    string UniqueName(string key, string baseName)
    {
        var name = baseName;
        for (int i = 2; Directory.Exists(ProfileDir(key, name)); i++) name = $"{baseName} ({i})";
        return name;
    }

    static void ClearAddonsFolder(string flavorPath)
    {
        var addons = Path.Combine(flavorPath, "Interface", "AddOns");
        if (!Directory.Exists(addons)) return;
        foreach (var d in Directory.EnumerateDirectories(addons).ToList())
        {
            var info = new DirectoryInfo(d);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                // just drop the link, never touch whatever it points at
                info.Delete();
                Log.Warn($"Removed linked addon folder {info.Name} (link only, target untouched)");
                continue;
            }
            ClearReadOnly(d);
            Directory.Delete(d, true);
        }
        foreach (var f in Directory.EnumerateFiles(addons))
        {
            File.SetAttributes(f, FileAttributes.Normal);
            File.Delete(f);
        }
    }

    // doesnt follow links
    static void ClearReadOnly(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir))
        {
            var attr = File.GetAttributes(f);
            if (attr.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(f, attr & ~FileAttributes.ReadOnly);
        }
        foreach (var d in Directory.EnumerateDirectories(dir))
            if (!new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)) ClearReadOnly(d);
    }

    static void CopyOver(string src, string dst)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        if (File.Exists(dst)) File.SetAttributes(dst, FileAttributes.Normal);
        File.Copy(src, dst, true);
    }

    static Manifest NewManifest(string key, string name) => new()
    {
        Flavor = key,
        Name = name,
        Created = DateTime.Now,
        Machine = Environment.MachineName
    };

    static void WriteManifest(string dir, Manifest m)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(m, Json));
    }

    static Manifest? ReadManifest(string dir)
    {
        var f = Path.Combine(dir, "manifest.json");
        if (!File.Exists(f)) return null;
        try { return JsonSerializer.Deserialize<Manifest>(File.ReadAllText(f), Json); }
        catch (JsonException ex)
        {
            Log.Warn($"Bad manifest in {dir}: {ex.Message}");
            return null;
        }
    }

    static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch (Exception ex) { Log.Warn($"Couldn't clean up {dir}: {ex.Message}"); }
    }
}
