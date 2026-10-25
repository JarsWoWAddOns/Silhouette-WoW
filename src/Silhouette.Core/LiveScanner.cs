using System.Text.RegularExpressions;

namespace Silhouette.Core;

public sealed class CategoryStats
{
    public int Files { get; set; }
    public long Bytes { get; set; }
}

public sealed record AddonInfo(string Folder, string Title, string Version, bool IsLink);

public sealed class LiveState
{
    public Dictionary<Category, List<string>> Files { get; } = FileClassifier.All.ToDictionary(c => c, _ => new List<string>());
    public Dictionary<Category, CategoryStats> Stats { get; } = FileClassifier.All.ToDictionary(c => c, _ => new CategoryStats());
    public List<AddonInfo> Addons { get; } = [];
    public int Accounts { get; set; }
    public int Characters { get; set; }
}

public static class LiveScanner
{
    static readonly EnumerationOptions Opts = new() { AttributesToSkip = 0, IgnoreInaccessible = true };
    static readonly Regex Codes = new(@"\|c[0-9a-fA-F]{8}|\|r|\|T[^|]*\|t|\|A[^|]*\|a", RegexOptions.Compiled);

    public static LiveState Scan(string flavorPath, bool includeAddonInfo = true)
    {
        var state = new LiveState();
        foreach (var top in new[] { Path.Combine(flavorPath, "Interface", "AddOns"), Path.Combine(flavorPath, "WTF") })
        {
            if (!Directory.Exists(top)) continue;
            foreach (var file in Walk(top))
            {
                var rel = Path.GetRelativePath(flavorPath, file).Replace('\\', '/');
                if (FileClassifier.Classify(rel) is not { } cat) continue;
                state.Files[cat].Add(rel);
                state.Stats[cat].Files++;
                state.Stats[cat].Bytes += SafeLength(file);
            }
        }

        var accountDir = Path.Combine(flavorPath, "WTF", "Account");
        if (Directory.Exists(accountDir))
        {
            var accounts = Directory.EnumerateDirectories(accountDir).Where(d => !IsSavedVars(d)).ToList();
            state.Accounts = accounts.Count;
            state.Characters = accounts.SelectMany(a => Directory.EnumerateDirectories(a).Where(d => !IsSavedVars(d)))
                .Sum(realm => Directory.EnumerateDirectories(realm).Count());
        }

        if (includeAddonInfo) state.Addons.AddRange(ReadAddons(flavorPath));
        return state;
    }

    // follows junctions so a saved profile gets real files, skips .git
    public static IEnumerable<string> Walk(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", Opts)) yield return f;
        foreach (var d in Directory.EnumerateDirectories(dir, "*", Opts))
        {
            if (Path.GetFileName(d).Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var f in Walk(d)) yield return f;
        }
    }

    public static IEnumerable<AddonInfo> ReadAddons(string flavorPath)
    {
        var addons = Path.Combine(flavorPath, "Interface", "AddOns");
        if (!Directory.Exists(addons)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(addons).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var folder = Path.GetFileName(dir);
            string title = folder, version = "";
            var toc = FindToc(dir, folder);
            if (toc != null)
            {
                foreach (var line in File.ReadLines(toc).Take(60))
                {
                    if (line.StartsWith("## Title:", StringComparison.OrdinalIgnoreCase))
                        title = Codes.Replace(line[9..], "").Trim();
                    else if (line.StartsWith("## Version:", StringComparison.OrdinalIgnoreCase))
                        version = line[11..].Trim();
                }
            }
            var isLink = new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint);
            yield return new AddonInfo(folder, string.IsNullOrWhiteSpace(title) ? folder : title, version, isLink);
        }
    }

    static string? FindToc(string dir, string folder)
    {
        foreach (var name in new[] { folder + ".toc", folder + "_Mainline.toc", folder + "-Mainline.toc" })
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return Directory.EnumerateFiles(dir, "*.toc").FirstOrDefault();
    }

    static bool IsSavedVars(string dir) => Path.GetFileName(dir).Equals("SavedVariables", StringComparison.OrdinalIgnoreCase);

    static long SafeLength(string file)
    {
        try { return new FileInfo(file).Length; } catch (IOException) { return 0; }
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} B"
    };
}
