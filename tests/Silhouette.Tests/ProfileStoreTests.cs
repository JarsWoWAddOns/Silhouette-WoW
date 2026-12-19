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

        var backup = store.Apply(flavor, "TV");

        Assert.False(Has("Interface/AddOns/AddonC/AddonC.toc"));          // addons mirrored
        Assert.True(Has("Interface/AddOns/AddonA/a.lua"));
        Assert.Equal("SET gxWindow \"1\"", Read("WTF/Config.wtf"));
        Assert.Equal("AddonADB = 1", Read("WTF/Account/ACCT/SavedVariables/AddonA.lua"));
        Assert.False(Directory.Exists(Path.Combine(flavor.Path, "WTF/Account/ACCT/Realm/Other")));  // wtf is cleared too
        Assert.Equal("TV", store.GetActive("retail"));

        // the backup has the desktop state and swaps back
        Assert.StartsWith(ProfileStore.BackupPrefix, backup);
        store.Apply(flavor, backup);
        Assert.True(Has("Interface/AddOns/AddonC/AddonC.toc"));
        Assert.Equal("desktop", Read("WTF/Config.wtf"));
        Assert.Equal("other char", Read("WTF/Account/ACCT/Realm/Other/config-cache.wtf"));
    }

    [Fact]
    public void Swap_only_touches_what_the_profile_contains()
    {
        // desktop <-> tv: settings move, addons stay put
        store.Save(flavor, "TV", [Category.AddonVars, Category.GameSettings]);
        Put("Interface/AddOns/AddonC/AddonC.toc", "## Title: C");
        Put("WTF/Account/ACCT/Realm/Char/AddOns.txt", "AddonC: enabled");
        Put("WTF/Account/ACCT/SavedVariables/AddonC.lua", "new");
        Put("WTF/Config.wtf", "desktop");
        store.Apply(flavor, "TV");

        Assert.True(Has("Interface/AddOns/AddonC/AddonC.toc"));
        Assert.Equal("AddonC: enabled", Read("WTF/Account/ACCT/Realm/Char/AddOns.txt"));
        Assert.False(Has("WTF/Account/ACCT/SavedVariables/AddonC.lua"));
        Assert.Equal("SET gxWindow \"1\"", Read("WTF/Config.wtf"));

        // and the other way round
        store.Save(flavor, "Addons", [Category.Addons]);
        Put("Interface/AddOns/AddonD/AddonD.toc", "## Title: D");
        Put("WTF/Config.wtf", "tweaked");
        Put("WTF/Account/ACCT/SavedVariables/AddonA.lua", "tweaked");
        store.Apply(flavor, "Addons");

        Assert.False(Has("Interface/AddOns/AddonD/AddonD.toc"));
        Assert.Equal("tweaked", Read("WTF/Config.wtf"));
        Assert.Equal("tweaked", Read("WTF/Account/ACCT/SavedVariables/AddonA.lua"));
    }

    [Fact]
    public void Swap_clears_leftovers_but_not_machine_files()
    {
        store.Save(flavor, "TV", [Category.GameSettings]);
        Put("WTF/gamecontrollerdb.txt", "pads");
        Put("WTF/Account/ACCT/config-cache.old", "old");
        store.Apply(flavor, "TV");

        Assert.False(Has("WTF/Config.wtf.old"));
        Assert.False(Has("WTF/Account/ACCT/config-cache.old"));
        Assert.True(Has("WTF/Account/ACCT/SavedVariables/AddonA.lua.bak"));  // addon settings, not in the profile
        Assert.Equal("pads", Read("WTF/gamecontrollerdb.txt"));
    }

    [Fact]
    public void Swap_refuses_when_the_profiles_files_are_gone()
    {
        var info = store.Save(flavor, "TV", FileClassifier.All);
        Directory.Delete(Path.Combine(info.Path, "files"), true);

        Assert.Throws<InvalidOperationException>(() => store.Apply(flavor, "TV"));
        Assert.True(Has("Interface/AddOns/AddonA/a.lua"));
        Assert.True(Has("WTF/Config.wtf"));
    }

    [Fact]
    public void Fresh_profile_keeps_nothing_and_backup_brings_it_back()
    {
        var info = store.CreateFresh(flavor, "Fresh", [], sync: true);

        var state = LiveScanner.Scan(flavor.Path);
        Assert.All(state.Stats.Values, s => Assert.Equal(0, s.Files));
        Assert.Empty(state.Addons);
        Assert.Equal(0, state.Characters);
        Assert.Equal("Fresh", store.GetActive("retail"));
        Assert.Equal(FileClassifier.All, info.Manifest.Categories);

        store.Apply(flavor, store.List("retail").Single(p => p.IsBackup).Name);
        Assert.True(Has("Interface/AddOns/AddonA/a.lua"));
        Assert.Equal("AddonADB = 1", Read("WTF/Account/ACCT/SavedVariables/AddonA.lua"));

        // empty on purpose, so swapping to it clears again
        store.Apply(flavor, "Fresh");
        Assert.All(LiveScanner.Scan(flavor.Path).Stats.Values, s => Assert.Equal(0, s.Files));
    }

    [Fact]
    public void Fresh_profile_keeps_whats_ticked()
    {
        store.CreateFresh(flavor, "Fresh", [Category.Addons], sync: false);

        Assert.True(Has("Interface/AddOns/AddonA/a.lua"));
        Assert.Equal("AddonA: enabled", Read("WTF/Account/ACCT/Realm/Char/AddOns.txt"));
        Assert.False(Has("WTF/Account/ACCT/SavedVariables/AddonA.lua"));
        Assert.False(BlizzardSync.IsOn(flavor.Path));
        Assert.Throws<ArgumentException>(() => store.CreateFresh(flavor, "fresh", [], sync: true));
        Assert.True(Has("Interface/AddOns/AddonA/a.lua"));
    }

    [Fact]
    public void Sync_flag_edits_only_its_own_lines()
    {
        Put("WTF/Config.wtf", "SET gxWindow \"1\"\r\nSET name \"\u00e9\"\r\nset SynchronizeConfig \"1\"\r\n");
        Assert.True(BlizzardSync.IsOn(flavor.Path));

        BlizzardSync.Set(flavor.Path, false);
        BlizzardSync.Set(flavor.Path, false);
        Assert.False(BlizzardSync.IsOn(flavor.Path));
        Assert.Equal(6, File.ReadAllLines(Path.Combine(flavor.Path, "WTF/Config.wtf")).Length);

        BlizzardSync.Set(flavor.Path, true);
        Assert.True(BlizzardSync.IsOn(flavor.Path));
        Assert.Equal("SET gxWindow \"1\"\r\nSET name \"\u00e9\"\r\n", Read("WTF/Config.wtf"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sync_flag_survives_a_swap(bool on)
    {
        BlizzardSync.Set(flavor.Path, !on);
        store.Save(flavor, "TV", FileClassifier.All);
        BlizzardSync.Set(flavor.Path, on);

        store.Apply(flavor, "TV");
        Assert.Equal(on, BlizzardSync.IsOn(flavor.Path));
        Assert.Contains("gxWindow", Read("WTF/Config.wtf"));
    }

    [Fact]
    public void Scan_has_stats_per_addon()
    {
        var a = LiveScanner.Scan(flavor.Path).Addons[0];
        Assert.Equal(2, a.Files);
        Assert.Equal(new FileInfo(Path.Combine(flavor.Path, "Interface/AddOns/AddonA/AddonA.toc")).Length + 1, a.Bytes);
        Assert.Equal("AddonADB = 1".Length + "AddonACharDB = 1".Length, a.VarsBytes);
        Assert.Equal(DateTime.Today, a.Updated?.Date);
    }

    [Fact]
    public void Import_takes_only_whats_ticked()
    {
        var zip = Path.Combine(temp, "TV.zip");
        store.Export(flavor, FileClassifier.All, zip);
        Assert.Equal(FileClassifier.All, ProfileStore.ReadZip(zip).Categories);

        var info = store.Import(zip, "Mine", [Category.GameSettings]);
        Assert.Equal("Mine", info.Name);
        Assert.Equal([Category.GameSettings], info.Manifest.Categories);
        Assert.False(Directory.Exists(Path.Combine(info.Path, "files", "Interface")));
        Assert.Throws<ArgumentException>(() => store.Import(zip, "Mine"));
    }

    [Fact]
    public void Swapping_to_the_oldest_backup_doesnt_prune_it()
    {
        Put("WTF/Config.wtf", "oldest");
        var first = store.Save(flavor, ProfileStore.BackupPrefix + "20200101-000000", FileClassifier.All, markActive: false).Name;
        for (int i = 1; i < ProfileStore.BackupsToKeep; i++)
            store.Save(flavor, $"{ProfileStore.BackupPrefix}20200102-00000{i}", [Category.GameSettings], markActive: false);
        Put("WTF/Config.wtf", "now");

        store.Apply(flavor, first);
        Assert.Equal("oldest", Read("WTF/Config.wtf"));
        Assert.True(Has("Interface/AddOns/AddonA/a.lua"));
        Assert.True(store.Exists("retail", first));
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

        store.Apply(flavor, "TV");

        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(Path.Combine(devFolder, "MyAddon.toc")));
    }

    [Fact]
    public void Swap_never_deletes_a_git_folder()
    {
        store.Save(flavor, "TV", [Category.Addons]);
        Put("Interface/AddOns/Mine/Mine.toc", "## Title: Mine");
        Put("Interface/AddOns/Mine/libs/a.lua", "a");
        Put("Interface/AddOns/Mine/.git/HEAD", "ref");
        Put("Interface/AddOns/AddonA/.git/HEAD", "ref");
        store.Apply(flavor, "TV");

        Assert.True(Has("Interface/AddOns/Mine/.git/HEAD"));
        Assert.True(Has("Interface/AddOns/AddonA/.git/HEAD"));
        Assert.True(Has("Interface/AddOns/AddonA/a.lua"));
        Assert.False(Has("Interface/AddOns/Mine/Mine.toc"));
        Assert.False(Directory.Exists(Path.Combine(flavor.Path, "Interface/AddOns/Mine/libs")));
        Assert.Equal(2, LiveScanner.Scan(flavor.Path).Addons.Count);
    }

    // like a virus scanner on the nas, opens every new file and hangs on to it
    sealed class Scanner : IDisposable
    {
        readonly FileSystemWatcher watcher;
        readonly List<FileStream> held = [];
        public int Held { get { lock (held) return held.Count; } }

        public Scanner(string dir)
        {
            Directory.CreateDirectory(dir);
            watcher = new FileSystemWatcher(dir) { IncludeSubdirectories = true, InternalBufferSize = 65536 };
            watcher.Created += (_, e) =>
            {
                try
                {
                    var f = new FileStream(e.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    lock (held) held.Add(f);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            };
            watcher.EnableRaisingEvents = true;
        }

        public void Dispose()
        {
            watcher.Dispose();
            lock (held) held.ForEach(f => f.Dispose());
        }
    }

    void PutLots() { for (int i = 0; i < 300; i++) Put($"Interface/AddOns/Big/{i}.lua", "x"); }

    [Fact]
    public void Saves_while_something_holds_the_files_open()
    {
        PutLots();
        using var scan = new Scanner(store.Root);
        store.Save(flavor, "TV", FileClassifier.All);
        Assert.True(scan.Held > 0);
        Assert.Equal("TV", Assert.Single(store.List("retail")).Name);
        Assert.Equal("TV", store.GetActive("retail"));
    }

    [Fact]
    public void Overwrites_while_something_holds_the_files_open()
    {
        store.Save(flavor, "TV", FileClassifier.All);
        PutLots();
        using (var scan = new Scanner(store.Root))
        {
            store.Save(flavor, "TV", [Category.Addons]);
            Assert.True(scan.Held > 0);
        }
        var p = Assert.Single(store.List("retail"));
        Assert.Equal([Category.Addons], p.Manifest.Categories);
        Assert.Equal(p.Manifest.Stats[Category.Addons].Files, Directory.GetFiles(Path.Combine(p.Path, "files"), "*", SearchOption.AllDirectories).Length);
        Assert.False(File.Exists(Path.Combine(p.Path, "files/WTF/Config.wtf")));
    }

    [Fact]
    public void Failed_overwrite_keeps_the_new_copy()
    {
        var old = store.Save(flavor, "TV", FileClassifier.All);
        Put("WTF/Config.wtf", "new");
        IOException ex;
        using (File.Open(Path.Combine(old.Path, "files/WTF/Config.wtf"), FileMode.Open, FileAccess.Read, FileShare.None))
            ex = Assert.ThrowsAny<IOException>(() => store.Save(flavor, "TV", FileClassifier.All));

        var kept = Assert.Single(Directory.GetDirectories(store.FlavorDir("retail"), ".tmp-*"));
        Assert.Contains(kept, ex.Message);
        Assert.True(File.Exists(Path.Combine(kept, "manifest.json")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(kept, "files/WTF/Config.wtf")));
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
        store.Apply(flavor, "TV");
        Assert.Equal(ProfileStore.BackupsToKeep, store.List("retail").Count(p => p.IsBackup));
    }
}
