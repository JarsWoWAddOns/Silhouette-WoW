namespace Silhouette.Core;

public enum Category { Addons, AddonVars, GameSettings }

public static class FileClassifier
{
    public static readonly Category[] All = [Category.Addons, Category.AddonVars, Category.GameSettings];

    // stuff wow regenerates or that shouldnt follow a profile around
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "shop2-pending-orders.txt", "gamecontrollerdb.txt", "GamePadConfig_Default.json"
    };

    // rel is relative to the flavor folder (_retail_ etc), either slash works
    public static Category? Classify(string rel)
    {
        var parts = rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts.Any(p => p is "." or "..")) return null;

        if (Eq(parts[0], "Interface") && Eq(parts[1], "AddOns"))
            return parts.Length >= 3 ? Category.Addons : null;

        if (!Eq(parts[0], "WTF")) return null;

        var name = parts[^1];
        if (Skip.Contains(name) || name.EndsWith(".old", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
            return null;

        if (parts.Length == 2)
            return Eq(name, "Config.wtf") ? Category.GameSettings : null;

        if (Eq(parts[1], "SavedVariables"))
            return name.StartsWith("Blizzard_AddOnList", StringComparison.OrdinalIgnoreCase) ? Category.Addons : Category.GameSettings;

        if (!Eq(parts[1], "Account")) return null;

        // any SavedVariables folder under Account, account or character level
        for (int i = 2; i < parts.Length - 1; i++)
            if (Eq(parts[i], "SavedVariables")) return Category.AddonVars;

        if (Eq(name, "AddOns.txt")) return Category.Addons;

        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".wtf" or ".txt" or ".md5" => Category.GameSettings,
            _ => null
        };
    }

    // same, plus the .old/.bak copies wow keeps beside the real files. those never get saved,
    // but they have to go when the real ones do
    public static Category? ClassifyForClear(string rel)
    {
        if (Classify(rel) is { } c) return c;
        if (!rel.EndsWith(".old", StringComparison.OrdinalIgnoreCase) && !rel.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) return null;

        // Config.wtf.old, but also config-cache.old
        var real = rel[..^4];
        return Classify(real) ?? Classify(real + ".txt");
    }

    public static string Label(Category c) => c switch
    {
        Category.Addons => "Addons",
        Category.AddonVars => "Addon settings",
        _ => "Game settings"
    };

    static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
