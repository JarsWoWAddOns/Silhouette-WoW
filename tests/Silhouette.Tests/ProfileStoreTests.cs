using System.IO.Compression;
using Silhouette.Core;

namespace Silhouette.Tests;

public sealed class ProfileStoreTests : IDisposable
{
    readonly string temp = Path.Combine(Path.GetTempPath(), "silhouette-tests-" + Guid.NewGuid().ToString("N"));
    readonly Flavor flavor;
    readonly ProfileStore store;

    public ProfileStoreTests()
    {
        var game = Path.Combine(temp, "World of Warcraft", "_retail_");
        flavor = new Flavor("retail", "Retail", game);
        store = new ProfileStore(Path.Combine(temp, "profiles"));

        Put("Interface/AddOns/AddonA/AddonA.toc", "## Title: |cff00ff00Addon A|r\n## Version: 1.0");
        Put("Interface/AddOns/AddonA/a.lua", "a");
        Put("Interface/AddOns/AddonB/AddonB.toc", "## Title: Addon B");
        Put("WTF/Config.wtf", "SET gxWindow \"1\"");
        Put("WTF/Config.wtf.old", "old");
        Put("WTF/SavedVariables/Blizzard_AddOnList.lua", "list");
        Put("WTF/SavedVariables/Blizzard_Console.lua", "console");
        Put("WTF/Account/ACCT/config-cache.wtf", "acct cfg");
        Put("WTF/Account/ACCT/bindings-cache.wtf", "binds");
        Put("WTF/Account/ACCT/SavedVariables/AddonA.lua", "AddonADB = 1");
        Put("WTF/Account/ACCT/SavedVariables/AddonA.lua.bak", "bak");
        Put("WTF/Account/ACCT/Realm/Char/AddOns.txt", "AddonA: enabled");
        Put("WTF/Account/ACCT/Realm/Char/config-cache.wtf", "char cfg");
        Put("WTF/Account/ACCT/Realm/Char/SavedVariables/AddonA.lua", "AddonACharDB = 1");
    }

    public void Dispose()
    {
        try { Directory.Delete(temp, true); } catch (IOException) { }
    }

    void Put(string rel, string text)
    {
        var p = Path.Combine(flavor.Path, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    string Read(string rel) => File.ReadAllText(Path.Combine(flavor.Path, rel));
    bool Has(string rel) => File.Exists(Path.Combine(flavor.Path, rel));

    [Theory]
    [InlineData("Interface/AddOns/Foo/Foo.lua", Category.Addons)]
    [InlineData("WTF/Account/A/R/C/AddOns.txt", Category.Addons)]
    [InlineData("WTF/SavedVariables/Blizzard_AddOnList.lua", Category.Addons)]
    [InlineData("WTF/Account/A/SavedVariables/Foo.lua", Category.AddonVars)]
    [InlineData("WTF/Account/A/R/C/SavedVariables/Foo.lua", Category.AddonVars)]
    [InlineData("WTF/Config.wtf", Category.GameSettings)]
    [InlineData("WTF/Account/A/bindings-cache.wtf", Category.GameSettings)]
    [InlineData("WTF/Account/A/macros-cache.txt", Category.GameSettings)]
    [InlineData("WTF/Account/A/R/C/layout-local.txt", Category.GameSettings)]
    [InlineData(@"WTF\Account\A\R\C\config-cache.wtf", Category.GameSettings)]
    public void Classifies_known_files(string rel, Category expected) => Assert.Equal(expected, FileClassifier.Classify(rel));

    [Theory]
    [InlineData("WTF/Config.wtf.old")]
    [InlineData("WTF/Account/A/SavedVariables/Foo.lua.bak")]
    [InlineData("WTF/Account/A/shop2-pending-orders.txt")]
    [InlineData("WTF/gamecontrollerdb.txt")]
    [InlineData("Interface/AddOns")]
    [InlineData("Data/data.000")]
    [InlineData("WTF/../../evil.txt")]
    [InlineData("Wow.exe")]
    public void Ignores_everything_else(string rel) => Assert.Null(FileClassifier.Classify(rel));

    [Fact]
    public void Scan_counts_and_reads_toc()
    {
        var state = LiveScanner.Scan(flavor.Path);
        Assert.Equal(2, state.Addons.Count);
        Assert.Equal("Addon A", state.Addons[0].Title);
        Assert.Equal("1.0", state.Addons[0].Version);
        Assert.Equal(1, state.Accounts);
        Assert.Equal(1, state.Characters);
        Assert.Equal(2, state.Stats[Category.AddonVars].Files);
    }

    [Fact]
    public void Swap_restores_saved_profile_and_backs_up_live()
    {
        store.Save(flavor, "TV", FileClassifier.All);

        // reconfigure everything
        Put("Interface/AddOns/AddonC/AddonC.toc", "## Title: C");
        Put("WTF/Config.wtf", "desktop");
        Put("WTF/Account/ACCT/SavedVariables/AddonA.lua", "changed");
        Put("WTF/Account/ACCT/Realm/Other/config-cache.wtf", "other char");

        var backup = store.Apply(flavor, "TV", FileClassifier.All);

        Assert.False(Has("Interface/AddOns/AddonC/AddonC.toc"));          // addons mirrored
        Assert.True(Has("Interface/AddOns/AddonA/a.lua"));
        Assert.Equal("SET gxWindow \"1\"", Read("WTF/Config.wtf"));
        Assert.Equal("AddonADB = 1", Read("WTF/Account/ACCT/SavedVariables/AddonA.lua"));
        Assert.Equal("other char", Read("WTF/Account/ACCT/Realm/Other/config-cache.wtf")); // wtf overlaid, not wiped
        Assert.Equal("TV", store.GetActive("retail"));

        // the backup has the desktop state and swaps back
        Assert.StartsWith(ProfileStore.BackupPrefix, backup);
        store.Apply(flavor, backup, FileClassifier.All);
        Assert.True(Has("Interface/AddOns/AddonC/AddonC.toc"));
        Assert.Equal("desktop", Read("WTF/Config.wtf"));
    }

    [Fact]
    public void Swap_only_touches_checked_categories()
    {
        store.Save(flavor, "TV", FileClassifier.All);
        Put("Interface/AddOns/AddonC/AddonC.toc", "## Title: C");
        Put("WTF/Config.wtf", "desktop");

        store.Apply(flavor, "TV", [Category.GameSettings]);

        Assert.True(Has("Interface/AddOns/AddonC/AddonC.toc"));
        Assert.Equal("SET gxWindow \"1\"", Read("WTF/Config.wtf"));
    }

    [Fact]
    public void Saved_profile_skips_junk()
    {
        var info = store.Save(flavor, "TV", FileClassifier.All);
        Assert.False(File.Exists(Path.Combine(info.Path, "files", "WTF", "Config.wtf.old")));
        Assert.False(File.Exists(Path.Combine(info.Path, "files", "WTF", "Account", "ACCT", "SavedVariables", "AddonA.lua.bak")));
        Assert.True(File.Exists(Path.Combine(info.Path, "manifest.json")));
    }

    [Fact]
    public void Export_then_import_round_trips()
    {
        var zip = Path.Combine(temp, "TV.zip");
        store.Export(flavor, [Category.AddonVars, Category.GameSettings], zip);

        var imported = store.Import(zip);
        Assert.Equal("retail", imported.Manifest.Flavor);
        Assert.Equal([Category.AddonVars, Category.GameSettings], imported.Manifest.Categories);
        Assert.True(File.Exists(Path.Combine(imported.Path, "files", "WTF", "Account", "ACCT", "SavedVariables", "AddonA.lua")));
        Assert.False(Directory.Exists(Path.Combine(imported.Path, "files", "Interface")));

        // second import doesnt clobber the first
        var again = store.Import(zip);
        Assert.NotEqual(imported.Name, again.Name);
    }

    [Fact]
    public void Import_ignores_paths_outside_the_profile()
    {
        var zip = Path.Combine(temp, "evil.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("manifest.json").Open()))
                w.Write("""{"App":"Silhouette","Flavor":"retail","Name":"evil","Categories":["GameSettings"]}""");
            using (var w = new StreamWriter(z.CreateEntry("files/../../../evil.txt").Open())) w.Write("x");
            using (var w = new StreamWriter(z.CreateEntry("files/WTF/Config.wtf").Open())) w.Write("ok");
        }

        var imported = store.Import(zip);
        Assert.True(File.Exists(Path.Combine(imported.Path, "files", "WTF", "Config.wtf")));
        Assert.False(File.Exists(Path.Combine(temp, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(store.Root, "evil.txt")));
    }

    [Fact]
    public void Import_rejects_non_silhouette_zips()
    {
        var zip = Path.Combine(temp, "random.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            using (var w = new StreamWriter(z.CreateEntry("readme.txt").Open())) w.Write("hi");
        Assert.Throws<InvalidDataException>(() => store.Import(zip));
    }

    [Fact]
    public void Swap_unlinks_junctioned_addon_without_touching_target()
    {
        var devFolder = Path.Combine(temp, "dev", "MyAddon");
        Directory.CreateDirectory(devFolder);
        File.WriteAllText(Path.Combine(devFolder, "MyAddon.toc"), "## Title: Mine");
        store.Save(flavor, "TV", [Category.Addons]);

        // junction, same as a typical addon dev setup (symlinks need admin)
        var link = Path.Combine(flavor.Path, "Interface", "AddOns", "MyAddon");
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{devFolder}\"")
               { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true }))
            p!.WaitForExit();
        Assert.True(new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint));

        store.Apply(flavor, "TV", [Category.Addons]);

        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(Path.Combine(devFolder, "MyAddon.toc")));
    }

    [Fact]
    public void Backups_are_pruned()
    {
        store.Save(flavor, "TV", FileClassifier.All);
        var flavorDir = store.FlavorDir("retail");
        for (int i = 0; i < 12; i++)
        {
            var b = Path.Combine(flavorDir, $"{ProfileStore.BackupPrefix}2020010{i % 10}-0000{i:00}");
            Directory.CreateDirectory(b);
            File.Copy(Path.Combine(flavorDir, "TV", "manifest.json"), Path.Combine(b, "manifest.json"));
        }
        store.Apply(flavor, "TV", [Category.GameSettings]);
        Assert.Equal(ProfileStore.BackupsToKeep, store.List("retail").Count(p => p.IsBackup));
    }
}
