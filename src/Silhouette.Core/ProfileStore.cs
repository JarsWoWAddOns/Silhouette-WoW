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
        // new names get written in place, renaming a fresh folder on a nas can fail.
        // only an overwrite goes through a temp folder
        var final = ProfileDir(flavor.Key, safe);
        bool replacing = Directory.Exists(final);
        var dir = replacing ? Path.Combine(FlavorDir(flavor.Key), TmpPrefix + Guid.NewGuid().ToString("N")) : final;
        var manifest = NewManifest(flavor.Key, safe);

        try
        {
            foreach (var cat in FileClassifier.All.Where(cats.Contains))
            {
                var st = new CategoryStats();
                foreach (var rel in state.Files[cat])
                {
                    var dst = Path.Combine(dir, "files", rel);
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
            WriteManifest(dir, manifest);  // last, no manifest = not a profile
        }
        catch
        {
            TryDelete(dir);
            throw;
        }

        // if (Directory.Exists(final)) Directory.Delete(final, true);
        // Directory.Move(tmp, final);
        if (replacing) Replace(dir, final);
        if (markActive && !safe.StartsWith(BackupPrefix)) SetActive(flavor.Key, safe);
        Log.Info($"Saved profile '{safe}' for {flavor.DisplayName} ({string.Join(", ", manifest.Categories.Select(FileClassifier.Label))}, {LiveScanner.FormatBytes(manifest.TotalBytes)})");
        return new ProfileInfo(safe, final, manifest);
    }

    // the old one is gone after the first step, so never throw away tmp if this fails
    static void Replace(string tmp, string final)
    {
        try
        {
            Retry(() => { if (Directory.Exists(final)) Directory.Delete(final, true); });
            try { Retry(() => Directory.Move(tmp, final)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Couldn't rename {tmp}, copying instead: {ex.Message}");
                var manifest = Path.Combine(tmp, "manifest.json");
                foreach (var f in LiveScanner.Walk(tmp).Where(f => f != manifest)) CopyOver(f, Path.Combine(final, Path.GetRelativePath(tmp, f)));
                CopyOver(manifest, Path.Combine(final, "manifest.json"));
                TryDelete(tmp);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Couldn't replace '{Path.GetFileName(final)}': {ex.Message}\n\nThe new copy is complete, it's in {tmp}", ex);
        }
    }

    // virus scan, indexer etc can have a file open for a second
    static void Retry(Action work)
    {
        for (int i = 0; ; i++)
        {
            try { work(); return; }
            catch (Exception ex) when (i < 4 && ex is IOException or UnauthorizedAccessException)
            {
                Log.Trace($"retrying: {ex.Message}");
                Thread.Sleep(100 << i);
            }
        }
    }

    // swap: back up whats live, clear everything the profile has a copy of, then copy it in.
    // categories the profile doesnt contain are left alone. returns the backup name
    public string Apply(Flavor flavor, string name, IProgress<string>? progress = null)
    {
        ThrowIfRunning(flavor);
        var dir = ProfileDir(flavor.Key, name);
        var manifest = ReadManifest(dir) ?? throw new InvalidOperationException($"Profile '{name}' not found.");
        // var toApply = FileClassifier.All.Where(c => cats.Contains(c) && manifest.Categories.Contains(c)).ToList();
        var cats = FileClassifier.All.Where(manifest.Categories.Contains).ToList();
        if (cats.Count == 0) throw new InvalidOperationException($"Profile '{name}' doesn't contain anything.");

        var filesRoot = Path.Combine(dir, "files");
        var byCat = Directory.Exists(filesRoot)
            ? LiveScanner.Walk(filesRoot)
                .Select(f => Path.GetRelativePath(filesRoot, f).Replace('\\', '/'))
                .GroupBy(rel => FileClassifier.Classify(rel))
                .Where(g => g.Key != null)
                .ToDictionary(g => g.Key!.Value, g => g.ToList())
            : [];

        // nas offline, dropbox half synced... dont clear the live folder for that
        foreach (var cat in cats)
        {
            int want = manifest.Stats.TryGetValue(cat, out var st) ? st.Files : 0;
            int have = byCat.TryGetValue(cat, out var found) ? found.Count : 0;
            if (want > 0 && have == 0)
                throw new InvalidOperationException($"'{name}' should have {want} files for {FileClassifier.Label(cat)}, but they're missing from {filesRoot}. Nothing was changed.");
            if (have < want) Log.Warn($"'{name}' has {have} of {want} files for {FileClassifier.Label(cat)}");
        }

        bool sync = BlizzardSync.IsOn(flavor.Path);
        var backup = Backup(flavor, cats, progress);
        try
        {
            progress?.Report("Clearing...");
            ClearLive(flavor.Path, cats);
            foreach (var cat in cats)
            {
                var files = byCat.TryGetValue(cat, out var l) ? l : [];
                int n = 0;
                foreach (var rel in files)
                {
                    CopyOver(Path.Combine(filesRoot, rel), Path.Combine(flavor.Path, rel));
                    if (++n % 500 == 0) progress?.Report($"Applying {FileClassifier.Label(cat)}: {n}/{files.Count}");
                }
                Log.Info($"Applied {FileClassifier.Label(cat)}: {files.Count} files");
            }

            // sync is this pc's choice, the profile doesnt get to flip it
            if (BlizzardSync.IsOn(flavor.Path) != sync) BlizzardSync.Set(flavor.Path, sync);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Halfway(ex, backup);
        }

        SetActive(flavor.Key, name);
        PruneBackups(flavor.Key, name);
        Log.Info($"Swapped {flavor.DisplayName} to '{name}'. Previous state saved as '{backup}'.");
        return backup;
    }

    // new profile from scratch. whatever isnt kept gets backed up and cleared, then the
    // result is saved as a full profile. keep nothing = like a fresh install
    public ProfileInfo CreateFresh(Flavor flavor, string name, IReadOnlyCollection<Category> keep, bool sync, IProgress<string>? progress = null)
    {
        ThrowIfRunning(flavor);
        var safe = NewName(flavor.Key, name);
        var clear = FileClassifier.All.Where(c => !keep.Contains(c)).ToList();
        var backup = clear.Count > 0 ? Backup(flavor, clear, progress) : null;
        try
        {
            progress?.Report("Clearing...");
            ClearLive(flavor.Path, clear);
            BlizzardSync.Set(flavor.Path, sync);
            var info = Save(flavor, safe, FileClassifier.All, progress);
            PruneBackups(flavor.Key, safe);
            if (backup != null) Log.Info($"Started fresh: {string.Join(", ", clear.Select(FileClassifier.Label))}. Previous state saved as '{backup}'.");
            return info;
        }
        catch (Exception ex) when (backup != null && ex is IOException or UnauthorizedAccessException)
        {
            throw Halfway(ex, backup);
        }
    }

    public void SetSync(Flavor flavor, bool on)
    {
        ThrowIfRunning(flavor);  // wow rewrites Config.wtf when it closes
        BlizzardSync.Set(flavor.Path, on);
    }

    static void ThrowIfRunning(Flavor flavor)
    {
        if (WowInstall.RunningIn(flavor.Path) is { } running)
            throw new InvalidOperationException($"Close WoW first, {running} is running from {flavor.Path}.");
    }

    static IOException Halfway(Exception ex, string? backup) =>
        new($"Stopped partway: {ex.Message}\n\nYour previous state is saved as '{backup}', swap to that to get it back.", ex);

    string Backup(Flavor flavor, IReadOnlyCollection<Category> cats, IProgress<string>? progress)
    {
        // unique so swapping back to a backup in the same second cant clobber it
        var backup = UniqueName(flavor.Key, BackupPrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        progress?.Report("Backing up current state...");
        Save(flavor, backup, cats, progress, markActive: false);
        return backup;
    }

    string NewName(string key, string name)
    {
        var safe = SanitizeName(name);
        if (safe.Length == 0) throw new ArgumentException("Profile name is empty.");
        if (safe.StartsWith(BackupPrefix, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException($"Names starting with {BackupPrefix} are reserved for backups.");
        if (Directory.Exists(ProfileDir(key, safe))) throw new ArgumentException($"There's already a profile called '{safe}'.");
        return safe;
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

    // whats in an export, without unpacking it
    public static Manifest ReadZip(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        return ReadZip(zip);
    }

    static Manifest ReadZip(ZipArchive zip)
    {
        var me = zip.GetEntry("manifest.json") ?? throw new InvalidDataException("Not a Silhouette export (no manifest.json).");
        using var s = me.Open();
        var m = JsonSerializer.Deserialize<Manifest>(s, Json) ?? throw new InvalidDataException("manifest.json is empty.");
        if (m.App != "Silhouette") throw new InvalidDataException("Not a Silhouette export.");
        if (SanitizeName(m.Flavor).Length == 0) throw new InvalidDataException("Export has no game version in its manifest.");
        return m;
    }

    // zip -> new saved profile under the flavor it was exported from. no name = the one in the
    // zip, no cats = everything in it
    public ProfileInfo Import(string zipPath, string? newName = null, IReadOnlyCollection<Category>? cats = null, IProgress<string>? progress = null)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var src = ReadZip(zip);
        var key = SanitizeName(src.Flavor);
        string name;
        if (newName != null) name = NewName(key, newName);
        else
        {
            var baseName = SanitizeName(string.IsNullOrWhiteSpace(src.Name) ? Path.GetFileNameWithoutExtension(zipPath) : src.Name);
            if (baseName.Length == 0 || baseName.StartsWith(BackupPrefix)) baseName = "imported";
            name = UniqueName(key, baseName);
        }
        var wanted = FileClassifier.All.Where(c => src.Categories.Contains(c) && (cats == null || cats.Contains(c))).ToList();
        if (wanted.Count == 0) throw new InvalidOperationException("Nothing selected that's in this zip.");

        Directory.CreateDirectory(FlavorDir(key));
        var final = ProfileDir(key, name);
        var filesRoot = Path.GetFullPath(Path.Combine(final, "files")) + Path.DirectorySeparatorChar;
        var manifest = NewManifest(key, name);
        manifest.Created = src.Created;
        manifest.Machine = src.Machine;
        manifest.Categories = wanted;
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
                if (cat != null && src.Categories.Contains(cat.Value) && !wanted.Contains(cat.Value)) continue;  // not ticked
                var dst = Path.GetFullPath(Path.Combine(final, "files", rel));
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
            WriteManifest(final, manifest);
            Log.Info($"Imported '{name}' for {key} from {zipPath}" + (skipped > 0 ? $" ({skipped} entries skipped)" : ""));
            return new ProfileInfo(name, final, manifest);
        }
        catch
        {
            TryDelete(final);
            throw;
        }
    }

    public void Delete(string key, string name)
    {
        var dir = ProfileDir(key, name);
        Retry(() => { if (Directory.Exists(dir)) Directory.Delete(dir, true); });
        if (string.Equals(GetActive(key), name, StringComparison.OrdinalIgnoreCase))
            File.Delete(Path.Combine(FlavorDir(key), "active.json"));
        Log.Info($"Deleted profile '{name}' ({key})");
    }

    // never the one that just got swapped in, even if its the oldest
    void PruneBackups(string key, string inUse)
    {
        foreach (var old in List(key).Where(p => p.IsBackup).Skip(BackupsToKeep).Where(p => p.Name != inUse))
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

    static void ClearLive(string flavorPath, IReadOnlyCollection<Category> cats)
    {
        if (cats.Contains(Category.Addons)) ClearAddonsFolder(flavorPath);
        var wtf = Path.Combine(flavorPath, "WTF");
        if (cats.Count == 0 || !Directory.Exists(wtf)) return;

        int n = 0;
        foreach (var f in LiveScanner.Walk(wtf).ToList())
        {
            if (FileClassifier.ClassifyForClear(Path.GetRelativePath(flavorPath, f)) is not { } cat || !cats.Contains(cat)) continue;
            File.SetAttributes(f, FileAttributes.Normal);
            File.Delete(f);
            n++;
        }
        var accounts = Path.Combine(wtf, "Account");
        if (Directory.Exists(accounts)) DropEmptyDirs(accounts);
        Log.Trace($"cleared {n} files from WTF for {string.Join(", ", cats)}");
    }

    static void DropEmptyDirs(string dir)
    {
        foreach (var d in Directory.EnumerateDirectories(dir).ToList())
        {
            if (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            DropEmptyDirs(d);
            if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
        }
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
            // ClearReadOnly(d);
            // Directory.Delete(d, true);
            DeleteAllButGit(d);
        }
        foreach (var f in Directory.EnumerateFiles(addons))
        {
            File.SetAttributes(f, FileAttributes.Normal);
            File.Delete(f);
        }
    }

    // saves skip .git, so a repo living in the addons folder has no copy anywhere. leave it be.
    // doesnt follow links
    static void DeleteAllButGit(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir).ToList())
        {
            File.SetAttributes(f, FileAttributes.Normal);
            File.Delete(f);
        }
        foreach (var d in Directory.EnumerateDirectories(dir).ToList())
        {
            if (Path.GetFileName(d).Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
            var info = new DirectoryInfo(d);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) info.Delete();
            else DeleteAllButGit(d);
        }
        if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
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
