using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Silhouette.Core;

public sealed record Flavor(string Key, string DisplayName, string Path)
{
    public override string ToString() => $"{DisplayName}  ({System.IO.Path.GetFileName(Path)})";
}

public static class WowInstall
{
    static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["retail"] = "Retail", ["beta"] = "Beta", ["ptr"] = "PTR", ["xptr"] = "XPTR",
        ["classic"] = "Classic", ["classic_era"] = "Classic Era", ["classic_beta"] = "Classic Beta",
        ["classic_ptr"] = "Classic PTR", ["classic_era_ptr"] = "Classic Era PTR",
    };

    public static string? FindRoot()
    {
        foreach (var candidate in RegistryCandidates().Concat(CommonPaths()))
        {
            if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate) && GetFlavors(candidate).Count > 0)
            {
                Log.Trace($"wow root found: {candidate}");
                return candidate;
            }
        }
        return null;
    }

    static IEnumerable<string> RegistryCandidates()
    {
        foreach (var hive in new[] { @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var key = Registry.LocalMachine.OpenSubKey(hive);
            if (key == null) continue;
            foreach (var sub in key.GetSubKeyNames())
            {
                using var app = key.OpenSubKey(sub);
                if (app?.GetValue("DisplayName") is string name && name.StartsWith("World of Warcraft", StringComparison.OrdinalIgnoreCase)
                    && app.GetValue("InstallLocation") is string loc)
                    yield return loc;
            }
        }

        // this one usually points at _retail_ so go up one
        using var bliz = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Blizzard Entertainment\World of Warcraft");
        if (bliz?.GetValue("InstallPath") is string ip)
            yield return Path.GetDirectoryName(ip.TrimEnd('\\', '/')) ?? ip;
    }

    static IEnumerable<string> CommonPaths()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            yield return Path.Combine(drive.Name, "Program Files (x86)", "World of Warcraft");
            yield return Path.Combine(drive.Name, "Program Files", "World of Warcraft");
            yield return Path.Combine(drive.Name, "Games", "World of Warcraft");
            yield return Path.Combine(drive.Name, "World of Warcraft");
        }
    }

    // any _something_ folder that looks like a game install, so new ones (wow forever etc) just show up
    public static List<Flavor> GetFlavors(string root)
    {
        var list = new List<Flavor>();
        if (!Directory.Exists(root)) return list;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var folder = Path.GetFileName(dir);
            if (folder.Length < 3 || folder[0] != '_' || folder[^1] != '_') continue;
            bool looksLikeGame = Directory.Exists(Path.Combine(dir, "WTF")) || Directory.Exists(Path.Combine(dir, "Interface"))
                || Directory.EnumerateFiles(dir, "Wow*.exe").Any();
            if (!looksLikeGame) continue;

            var key = folder.Trim('_');
            var display = Names.TryGetValue(key, out var n) ? n
                : string.Join(" ", key.Split('_').Select(w => w.Length > 0 ? char.ToUpper(w[0]) + w[1..] : w));
            list.Add(new Flavor(key, display, dir));
        }
        return list.OrderBy(f => f.Key == "retail" ? 0 : 1).ThenBy(f => f.DisplayName).ToList();
    }

    static readonly Regex WowProcess = new(@"^Wow(?!Up)\w*$", RegexOptions.IgnoreCase);

    // returns a description of the wow process using this flavor, or null
    public static string? RunningIn(string flavorPath)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(flavorPath)) + Path.DirectorySeparatorChar;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (!WowProcess.IsMatch(p.ProcessName)) continue;
                try
                {
                    var file = p.MainModule?.FileName;
                    if (file != null && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return $"{p.ProcessName}.exe (pid {p.Id})";
                }
                catch (Exception)
                {
                    // cant read the path, play it safe
                    return $"{p.ProcessName}.exe (pid {p.Id}, path unknown)";
                }
            }
        }
        return null;
    }
}
