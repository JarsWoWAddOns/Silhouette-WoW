using System.Text;
using System.Text.RegularExpressions;

namespace Silhouette.Core;

// wow keeps keybinds, macros, chat and cvars on blizzards servers and can put them back at
// login. these cvars in Config.wtf switch that off for one pc. not there = on
public static class BlizzardSync
{
    // synchronizeSettings used to be the master switch, gone since 10.2.5
    static readonly string[] CVars = ["synchronizeConfig", "synchronizeBindings", "synchronizeMacros", "synchronizeChatFrames"];
    static readonly Regex SetLine = new(@"^\s*SET\s+(\S+)\s+""?([^""]*)""?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static string ConfigPath(string flavorPath) => Path.Combine(flavorPath, "WTF", "Config.wtf");

    public static bool IsOn(string flavorPath)
    {
        var file = ConfigPath(flavorPath);
        if (!File.Exists(file)) return true;
        var off = File.ReadLines(file, Encoding.Latin1).Select(l => SetLine.Match(l))
            .Where(m => m.Success && m.Groups[2].Value.Trim() == "0")
            .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // just these two, wow may drop the lines it doesnt know
        return !(off.Contains("synchronizeConfig") && off.Contains("synchronizeBindings"));
    }

    public static void Set(string flavorPath, bool on)
    {
        var file = ConfigPath(flavorPath);
        if (on && !File.Exists(file)) return;

        // latin1 so every other byte goes back exactly how it was
        var lines = File.Exists(file)
            ? File.ReadAllLines(file, Encoding.Latin1).Where(l => !CVars.Contains(SetLine.Match(l).Groups[1].Value, StringComparer.OrdinalIgnoreCase)).ToList()
            : [];
        if (!on) lines.AddRange(CVars.Select(c => $"SET {c} \"0\""));

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (File.Exists(file)) File.SetAttributes(file, FileAttributes.Normal);
        File.WriteAllLines(file, lines, Encoding.Latin1);
        Log.Info($"Blizzard sync {(on ? "on" : "off")} in {file}");
    }
}
