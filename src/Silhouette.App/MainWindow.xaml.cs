using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Silhouette.Core;

namespace Silhouette.App;

public partial class MainWindow : Window
{
    readonly AppSettings settings = AppSettings.Load();
    ProfileStore store;
    List<Flavor> flavors = [];
    Flavor? current;
    bool busy;
    TaskCompletionSource<bool>? asked;
    string? zipPath;
    Manifest? zip;

    sealed record AddonRow(string Title, string Version, string Folder, string Files, string Size, string Vars, string Updated);
    sealed record ProfileRow(string Name, string Contains, string Saved, string Size, bool Active, ProfileInfo Info);
    sealed record MenuRow(string Heading, string Name, string Info, bool On, object Value);

    public MainWindow()
    {
        InitializeComponent();
        store = new ProfileStore(settings.ProfilesRoot);
        Log.Line += line => Dispatcher.BeginInvoke(() =>
        {
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();
        });
        FitColumns(AddonList, 25, 12, 22, 8, 10, 11, 12);
        FitColumns(ProfileList, 38, 34, 17, 11);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int on = 1;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));  // dark title bar
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // gridview columns dont stretch by themselves
    static void FitColumns(ListView list, params double[] share)
    {
        list.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            double room = Math.Max(0, list.ActualWidth - 20);
            var cols = ((GridView)list.View).Columns;
            for (int i = 0; i < share.Length; i++) cols[i].Width = room * share[i] / share.Sum();
        };
    }

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Log.Info($"Silhouette started, log file: {Log.FilePath}");
        LogPathText.Text = Log.FilePath ?? "";
        if (string.IsNullOrWhiteSpace(settings.WowRoot) || !Directory.Exists(settings.WowRoot))
        {
            settings.WowRoot = WowInstall.FindRoot();
            if (settings.WowRoot == null) Log.Warn("Couldn't find WoW automatically, pick the World of Warcraft folder on the Settings page.");
        }
        WowRootBox.Text = settings.WowRoot ?? "";
        ProfilesRootBox.Text = settings.ProfilesRoot;
        AddonsCheck.IsChecked = settings.Categories.Contains(Category.Addons);
        VarsCheck.IsChecked = settings.Categories.Contains(Category.AddonVars);
        SettingsCheck.IsChecked = settings.Categories.Contains(Category.GameSettings);
        LoadFlavors();
        if (current == null) SettingsTab.IsChecked = true;
        await RefreshAll();
    }

    // half a swap is worse than waiting for it
    void Window_Closing(object? sender, CancelEventArgs e) => e.Cancel = busy;

    // wow might have been opened or closed since
    async void Window_Activated(object? sender, EventArgs e)
    {
        if (current is not { } flavor || busy) return;
        var running = await Task.Run(() => WowInstall.RunningIn(flavor.Path));
        if (flavor == current) ShowRunning(running);
    }

    void ShowRunning(string? running)
    {
        RunningText.Text = running != null ? $"WoW is running ({running}), close it before swapping" : "WoW is closed";
        RunningText.Foreground = Brush(running != null ? "Warn" : "Dim");
        SyncCheck.IsEnabled = running == null;
    }

    Brush Brush(string key) => (Brush)FindResource(key);

    // pages

    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        static Visibility If(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        CurrentPage.Visibility = CurrentActions.Visibility = If(CurrentTab.IsChecked == true);
        ProfilesPage.Visibility = ProfileActions.Visibility = If(ProfilesTab.IsChecked == true);
        SettingsPage.Visibility = If(SettingsTab.IsChecked == true);
    }

    void LoadFlavors()
    {
        flavors = settings.WowRoot != null ? WowInstall.GetFlavors(settings.WowRoot) : [];
        current = flavors.FirstOrDefault(f => f.Key == settings.LastFlavor) ?? flavors.FirstOrDefault();
        if (flavors.Count > 0) Log.Trace($"flavors: {string.Join(", ", flavors.Select(f => f.Key))}");
    }

    async Task SetFlavor(Flavor flavor)
    {
        current = flavor;
        settings.LastFlavor = flavor.Key;
        settings.Save();
        await RefreshAll();
    }

    async Task RefreshAll()
    {
        var flavor = current;
        VersionDrop.Content = flavor?.DisplayName ?? "None found";
        VersionItems.ItemsSource = flavors.Select(f => new MenuRow("", f.DisplayName, Path.GetFileName(f.Path), f == flavor, f)).ToList();
        CreateButton.IsEnabled = SyncCheck.IsEnabled = flavor != null;
        RefreshProfiles();
        if (flavor == null)
        {
            FolderText.Text = "No game version found";
            AccountsText.Text = CharactersText.Text = AddonCount.Text = RunningText.Text = "";
            AddonList.ItemsSource = null;
            return;
        }

        FolderText.Text = flavor.Path;
        FolderText.ToolTip = flavor.Path;
        SetStatus($"Scanning {flavor.DisplayName}...");
        var (state, running, sync) = await Task.Run(() => (LiveScanner.Scan(flavor.Path), WowInstall.RunningIn(flavor.Path), BlizzardSync.IsOn(flavor.Path)));
        if (flavor != current) return;  // switched again while that was going
        SetStatus(null);

        AccountsText.Text = $"{state.Accounts}";
        CharactersText.Text = $"{state.Characters}";
        SyncCheck.IsChecked = sync;
        ShowStats(state.Stats[Category.Addons], AddonsFiles, AddonsSize);
        ShowStats(state.Stats[Category.AddonVars], VarsFiles, VarsSize);
        ShowStats(state.Stats[Category.GameSettings], SettingsFiles, SettingsSize);
        AddonCount.Text = state.Addons.Count == 1 ? "1 folder" : $"{state.Addons.Count} folders";
        NoAddonsText.Visibility = state.Addons.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AddonList.ItemsSource = state.Addons.Select(a => new AddonRow(a.Title, a.Version, a.IsLink ? a.Folder + "  (link)" : a.Folder,
            $"{a.Files:N0}", LiveScanner.FormatBytes(a.Bytes), a.VarsBytes > 0 ? LiveScanner.FormatBytes(a.VarsBytes) : "", a.Updated?.ToString("yyyy-MM-dd") ?? "")).ToList();
        ShowRunning(running);

        static void ShowStats(CategoryStats s, TextBlock files, TextBlock size)
        {
            files.Text = s.Files == 1 ? "1 file" : $"{s.Files:N0} files";
            size.Text = LiveScanner.FormatBytes(s.Bytes);
        }
    }

    void RefreshProfiles()
    {
        var list = current != null ? store.List(current.Key) : [];
        var active = current != null ? store.GetActive(current.Key) : null;
        bool IsActive(ProfileInfo p) => string.Equals(p.Name, active, StringComparison.OrdinalIgnoreCase);

        ActiveText.Text = active ?? "nothing yet";
        ProfileDrop.Content = active ?? "None yet";
        ProfileList.ItemsSource = list.Select(p => new ProfileRow(p.Name, Contains(p.Manifest), p.Manifest.Created.ToString("yyyy-MM-dd HH:mm"),
            LiveScanner.FormatBytes(p.Manifest.TotalBytes), IsActive(p), p)).ToList();

        var firstBackup = list.FirstOrDefault(p => p.IsBackup);
        ProfileItems.ItemsSource = list.Select((p, i) => new MenuRow(p == firstBackup ? "BACKUPS" : i == 0 ? "SAVED" : "", p.Name,
            p.Manifest.Created.ToString("yyyy-MM-dd"), IsActive(p), p)).ToList();
        NoProfilesText.Visibility = NothingSavedText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProfileList_SelectionChanged(this, null);
    }

    // a category with no files still counts, swapping to it clears that category
    static string Contains(Manifest m)
    {
        bool Empty(Category c) => !m.Stats.TryGetValue(c, out var s) || s.Files == 0;
        if (m.Categories.Count == FileClassifier.All.Length && m.Categories.All(Empty)) return "Fresh install";
        return string.Join(", ", m.Categories.Select(c => FileClassifier.Label(c) + (Empty(c) ? " (empty)" : "")));
    }

    // dropdowns

    // without this, clicking the button to close its menu opens it right back up
    void Menu_Opened(object? sender, EventArgs e) => ((ToggleButton)((Popup)sender!).PlacementTarget).IsHitTestVisible = false;
    void Menu_Closed(object? sender, EventArgs e)
    {
        var button = (ToggleButton)((Popup)sender!).PlacementTarget;
        Dispatcher.BeginInvoke(() => button.IsHitTestVisible = true, DispatcherPriority.Background);
    }

    async void VersionPick_Click(object sender, RoutedEventArgs e)
    {
        VersionDrop.IsChecked = false;
        await SetFlavor((Flavor)((MenuRow)((Button)sender).DataContext).Value);
    }

    async void ProfilePick_Click(object sender, RoutedEventArgs e)
    {
        ProfileDrop.IsChecked = false;
        await Swap((ProfileInfo)((MenuRow)((Button)sender).DataContext).Value);
    }

    // dialogs

    Task<bool> Ask(string title, string text, string yes, string no = "Cancel")
    {
        AskTitle.Text = title;
        AskText.Text = text;
        AskYes.Content = yes;
        AskYes.Visibility = yes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AskNo.Content = no;
        asked = new TaskCompletionSource<bool>();
        ShowOverlay(AskPanel, yes.Length > 0 ? AskYes : AskNo);
        return asked.Task;
    }

    Task Tell(string title, string text) => Ask(title, text, "", "Close");

    void ShowOverlay(Border panel, Control focus)
    {
        AskPanel.Visibility = CreatePanel.Visibility = Visibility.Collapsed;
        panel.Visibility = Overlay.Visibility = Visibility.Visible;
        Body.IsEnabled = false;
        Dispatcher.BeginInvoke(() => focus.Focus(), DispatcherPriority.Input);
    }

    void HideOverlay()
    {
        Overlay.Visibility = Visibility.Collapsed;
        Body.IsEnabled = !busy;
    }

    void Answer(bool yes)
    {
        HideOverlay();
        asked?.TrySetResult(yes);
    }

    void AskYes_Click(object sender, RoutedEventArgs e) => Answer(true);
    void AskNo_Click(object sender, RoutedEventArgs e) => Answer(false);

    void SetStatus(string? what)
    {
        StatusText.Text = what ?? "Ready";
        StatusText.Foreground = StatusDot.Fill = Brush(what == null ? "Good" : "Warn");
    }

    // runs work off the ui thread, locks the window, reports errors
    async Task<bool> RunBusy(string what, Action<IProgress<string>> work)
    {
        string? failed = null;
        busy = true;
        Body.IsEnabled = false;
        var progress = new Progress<string>(s => { if (busy) SetStatus(s); });
        try
        {
            SetStatus(what);
            await Task.Run(() => work(progress));
        }
        catch (Exception ex)
        {
            Log.Error($"{what} failed: {ex.Message}");
            Log.Trace(ex.ToString());
            failed = ex.Message;
        }
        finally
        {
            busy = false;
            SetStatus(null);
            Body.IsEnabled = true;
        }
        if (failed != null) await Tell("That didn't work", failed);
        return failed == null;
    }

    // current page

    static List<Category> Ticked(CheckBox addons, CheckBox vars, CheckBox game)
    {
        var list = new List<Category>();
        if (addons.IsChecked == true) list.Add(Category.Addons);
        if (vars.IsChecked == true) list.Add(Category.AddonVars);
        if (game.IsChecked == true) list.Add(Category.GameSettings);
        return list;
    }

    List<Category> SelectedCategories() => Ticked(AddonsCheck, VarsCheck, SettingsCheck);

    static string Labels(IEnumerable<Category> cats) => string.Join(", ", cats.Select(FileClassifier.Label));

    void Category_Click(object sender, RoutedEventArgs e)
    {
        settings.Categories = SelectedCategories();
        settings.Save();
    }

    async void SyncCheck_Click(object sender, RoutedEventArgs e)
    {
        if (current is not { } flavor) return;
        bool on = SyncCheck.IsChecked == true;
        await RunBusy("Changing sync...", _ => store.SetSync(flavor, on));
        SyncCheck.IsChecked = BlizzardSync.IsOn(flavor.Path);
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAll();

    async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (current is not { } flavor) return;
        var cats = SelectedCategories();
        var name = ProfileStore.SanitizeName(NameBox.Text);
        if (name.Length == 0) { await Tell("No name", "Type a profile name first, like TV or Desktop."); return; }
        if (name.StartsWith(ProfileStore.BackupPrefix, StringComparison.OrdinalIgnoreCase)) { await Tell("Can't use that name", $"Names starting with {ProfileStore.BackupPrefix} are reserved for backups."); return; }
        if (cats.Count == 0) { await Tell("Nothing ticked", "Tick at least one of Addons, Addon settings or Game settings."); return; }
        if (store.Exists(flavor.Key, name) && !await Ask($"Replace '{name}'?", $"It gets overwritten with what's live now: {Labels(cats)}.", "Replace")) return;

        if (await RunBusy($"Saving '{name}'...", p => store.Save(flavor, name, cats, p)))
        {
            NameBox.Clear();
            RefreshProfiles();
        }
    }

    async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (current is not { } flavor) return;
        var cats = SelectedCategories();
        if (cats.Count == 0) { await Tell("Nothing ticked", "Tick at least one of Addons, Addon settings or Game settings."); return; }
        var label = ProfileStore.SanitizeName(NameBox.Text);
        var dlg = new SaveFileDialog
        {
            Filter = "Zip files (*.zip)|*.zip",
            FileName = $"Silhouette-{flavor.Key}-{(label.Length > 0 ? label : "current")}-{DateTime.Now:yyyyMMdd}.zip",
            InitialDirectory = Directory.Exists(settings.ProfilesRoot) ? settings.ProfilesRoot : null
        };
        if (dlg.ShowDialog(this) != true) return;
        await RunBusy("Exporting...", p => store.Export(flavor, cats, dlg.FileName, p));
    }

    // create

    void Create_Click(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        MakeNew.IsChecked = true;
        MakeSync.IsChecked = SyncCheck.IsChecked;
        ResetMake();
        ShowOverlay(CreatePanel, MakeName);
    }

    void MakeMode_Click(object sender, RoutedEventArgs e) => ResetMake();

    // new starts with nothing ticked, import with everything
    void ResetMake()
    {
        bool import = MakeImport.IsChecked == true;
        (zipPath, zip) = (null, null);
        MakeName.Text = "";
        foreach (var box in new[] { MakeAddons, MakeVars, MakeSettings }) (box.IsChecked, box.IsEnabled) = (import, true);
        ZipRow.Visibility = import ? Visibility.Visible : Visibility.Collapsed;
        MakeSyncRow.Visibility = import ? Visibility.Collapsed : Visibility.Visible;
        MakeCaps.Text = import ? "IMPORT" : "KEEP EXISTING";
        MakeGo.Content = import ? "Import" : "Create";
        UpdateMake();
    }

    void MakeTick_Click(object sender, RoutedEventArgs e) => UpdateMake();
    void MakeName_TextChanged(object sender, TextChangedEventArgs e) => UpdateMake();
    void MakeCancel_Click(object sender, RoutedEventArgs e) => HideOverlay();

    void BrowseZip_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Silhouette export (*.zip)|*.zip", InitialDirectory = Directory.Exists(settings.ProfilesRoot) ? settings.ProfilesRoot : null };
        if (dlg.ShowDialog(this) == true) UseZip(dlg.FileName);
    }

    void UseZip(string path)
    {
        try
        {
            (zipPath, zip) = (path, ProfileStore.ReadZip(path));
        }
        catch (Exception ex)
        {
            Log.Error($"Couldn't read {path}: {ex.Message}");
            (zipPath, zip) = (null, null);
            UpdateMake();
            MakeText.Text = $"Can't use {Path.GetFileName(path)}: {ex.Message}";
            return;
        }
        Offer(MakeAddons, Category.Addons);
        Offer(MakeVars, Category.AddonVars);
        Offer(MakeSettings, Category.GameSettings);
        if (MakeName.Text.Trim().Length == 0) MakeName.Text = ProfileStore.SanitizeName(zip.Name);
        UpdateMake();

        void Offer(CheckBox box, Category c) => box.IsChecked = box.IsEnabled = zip.Categories.Contains(c);
    }

    void UpdateMake()
    {
        if (current is not { } flavor) return;
        bool import = MakeImport.IsChecked == true;
        var ticked = Ticked(MakeAddons, MakeVars, MakeSettings);
        var name = ProfileStore.SanitizeName(MakeName.Text);
        var key = import && zip != null ? ProfileStore.SanitizeName(zip.Flavor) : flavor.Key;
        bool taken = name.Length > 0 && Directory.Exists(store.ProfileDir(key, name));
        bool reserved = name.StartsWith(ProfileStore.BackupPrefix, StringComparison.OrdinalIgnoreCase);

        ZipText.Text = zipPath != null ? Path.GetFileName(zipPath) : "None picked";
        ZipText.ToolTip = zipPath;
        MakeGo.IsEnabled = name.Length > 0 && !taken && !reserved && (!import || (zip != null && ticked.Count > 0));
        MakeText.Text = taken ? $"There's already a profile called '{name}'."
            : reserved ? $"Names starting with {ProfileStore.BackupPrefix} are reserved for backups."
            : import ? $"Goes into your saved profiles{(zip != null ? $" for {NameOf(key)}" : "")}. Nothing live changes until you swap to it."
            : NewText(flavor, ticked);
    }

    string NameOf(string key) => flavors.FirstOrDefault(f => f.Key == key)?.DisplayName ?? key;

    string NewText(Flavor flavor, List<Category> keep)
    {
        var fresh = FileClassifier.All.Except(keep).ToList();
        var text = fresh.Count == 0 ? $"{flavor.DisplayName} stays as it is, saved under a new name."
            : (keep.Count == 0 ? $"{flavor.DisplayName} starts over like a fresh install: no addons, default settings." : $"Starts fresh: {Labels(fresh)}.")
              + " What's live now gets backed up first, so you can swap back.";
        if (fresh.Contains(Category.GameSettings) && MakeSync.IsChecked == true) text += " With sync on, Blizzard can put keybinds and macros back at login.";
        return text;
    }

    async void MakeGo_Click(object sender, RoutedEventArgs e)
    {
        if (current is not { } flavor) return;
        var name = ProfileStore.SanitizeName(MakeName.Text);
        var ticked = Ticked(MakeAddons, MakeVars, MakeSettings);
        HideOverlay();

        if (MakeImport.IsChecked != true)
        {
            bool sync = MakeSync.IsChecked == true;
            await RunBusy($"Creating '{name}'...", p => store.CreateFresh(flavor, name, ticked, sync, p));
            await RefreshAll();
            return;
        }

        if (zipPath is not { } path) return;
        ProfileInfo? made = null;
        if (!await RunBusy("Importing...", p => made = store.Import(path, name, ticked, p)) || made == null) return;

        var match = flavors.FirstOrDefault(f => f.Key == made.Manifest.Flavor);
        if (match == null)
        {
            await Tell($"Imported '{made.Name}'", $"It's for '{made.Manifest.Flavor}', which isn't in this WoW folder. It's saved in {made.Path}.");
            return;
        }
        if (match != current) await SetFlavor(match);
        else RefreshProfiles();
        ProfilesTab.IsChecked = true;
        ProfileList.SelectedItem = ProfileList.Items.Cast<ProfileRow>().FirstOrDefault(r => r.Name == made.Name);
    }

    // profiles page

    void ProfileList_SelectionChanged(object sender, SelectionChangedEventArgs? e) =>
        DeleteButton.IsEnabled = SwapButton.IsEnabled = ProfileList.SelectedItem != null;

    async void Swap_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileList.SelectedItem is ProfileRow row) await Swap(row.Info);
    }

    async void ProfileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // not the header or the empty bit underneath
        if ((e.OriginalSource as FrameworkElement)?.DataContext is ProfileRow row) await Swap(row.Info);
    }

    // the profile decides what gets swapped, not the ticks on the current page
    async Task Swap(ProfileInfo profile)
    {
        if (current is not { } flavor) return;
        var cats = FileClassifier.All.Where(profile.Manifest.Categories.Contains).ToList();
        var rest = FileClassifier.All.Except(cats).ToList();
        var text = $"Cleared and replaced: {Labels(cats)}\n" + (rest.Count > 0 ? $"Left alone: {Labels(rest)}\n" : "") +
                   "\nWhat's live now gets backed up first, so you can swap back.";
        if (!await Ask($"Swap {flavor.DisplayName} to '{profile.Name}'?", text, "Swap")) return;

        await RunBusy($"Swapping to '{profile.Name}'...", p => store.Apply(flavor, profile.Name, p));
        await RefreshAll();
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = ProfileList.SelectedItem is ProfileRow row ? row.Info.Path
            : current != null ? store.FlavorDir(current.Key) : settings.ProfilesRoot;
        OpenInExplorer(dir);
    }

    static void OpenInExplorer(string dir)
    {
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (current is not { } flavor || ProfileList.SelectedItem is not ProfileRow row) return;
        if (!await Ask($"Delete '{row.Name}'?", "The live game folder isn't touched.", "Delete")) return;
        await RunBusy($"Deleting '{row.Name}'...", _ => store.Delete(flavor.Key, row.Name));
        RefreshProfiles();
    }

    // settings page

    async void BrowseWow_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Pick the World of Warcraft folder (the one with _retail_ in it)" };
        if (dlg.ShowDialog(this) != true) return;
        await SetWowRoot(dlg.FolderName);
    }

    async void WowRootBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (WowRootBox.Text != (settings.WowRoot ?? "")) await SetWowRoot(WowRootBox.Text);
    }

    async Task SetWowRoot(string path)
    {
        path = path.Trim();
        // let people pick _retail_ itself
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (name.StartsWith('_') && name.EndsWith('_')) path = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path;
        WowRootBox.Text = path;
        settings.WowRoot = path;
        settings.Save();
        LoadFlavors();
        if (current == null) Log.Warn($"No game versions (_retail_, _beta_, ...) found in {path}");
        await RefreshAll();
    }

    void BrowseProfiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Where should Silhouette keep saved profiles?" };
        if (dlg.ShowDialog(this) != true) return;
        SetProfilesRoot(dlg.FolderName);
    }

    void ProfilesRootBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (ProfilesRootBox.Text != settings.ProfilesRoot) SetProfilesRoot(ProfilesRootBox.Text);
    }

    void SetProfilesRoot(string path)
    {
        path = path.Trim();
        if (path.Length == 0) return;
        ProfilesRootBox.Text = path;
        settings.ProfilesRoot = path;
        settings.Save();
        store = new ProfileStore(path);
        Log.Info($"Profiles folder: {path}");
        RefreshProfiles();
    }

    void OpenLogs_Click(object sender, RoutedEventArgs e) => OpenInExplorer(Path.Combine(AppSettings.AppDataDir, "logs"));
}
