using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Silhouette.Core;

namespace Silhouette.App;

public partial class MainWindow : Window
{
    readonly AppSettings settings = AppSettings.Load();
    ProfileStore store;
    bool loading = true;

    sealed record AddonRow(string Title, string Version, string FolderLabel);

    sealed record ProfileRow(string Name, string Contains, string Saved, string Size, ProfileInfo Info);

    public MainWindow()
    {
        InitializeComponent();
        store = new ProfileStore(settings.ProfilesRoot);
        Log.Line += line => Dispatcher.BeginInvoke(() =>
        {
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();
        });
    }

    Flavor? CurrentFlavor => FlavorBox.SelectedItem as Flavor;

    List<Category> SelectedCategories()
    {
        var list = new List<Category>();
        if (AddonsCheck.IsChecked == true) list.Add(Category.Addons);
        if (VarsCheck.IsChecked == true) list.Add(Category.AddonVars);
        if (SettingsCheck.IsChecked == true) list.Add(Category.GameSettings);
        return list;
    }

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Log.Info($"Silhouette started, log file: {Log.FilePath}");
        if (string.IsNullOrWhiteSpace(settings.WowRoot) || !Directory.Exists(settings.WowRoot))
        {
            settings.WowRoot = WowInstall.FindRoot();
            if (settings.WowRoot == null) Log.Warn("Couldn't find WoW automatically, use Browse to pick the World of Warcraft folder.");
        }
        WowRootBox.Text = settings.WowRoot ?? "";
        ProfilesRootBox.Text = settings.ProfilesRoot;
        AddonsCheck.IsChecked = settings.Categories.Contains(Category.Addons);
        VarsCheck.IsChecked = settings.Categories.Contains(Category.AddonVars);
        SettingsCheck.IsChecked = settings.Categories.Contains(Category.GameSettings);
        loading = false;
        LoadFlavors();
        await RefreshAll();
    }

    void LoadFlavors()
    {
        var flavors = settings.WowRoot != null ? WowInstall.GetFlavors(settings.WowRoot) : [];
        FlavorBox.ItemsSource = flavors;
        FlavorBox.SelectedItem = flavors.FirstOrDefault(f => f.Key == settings.LastFlavor) ?? flavors.FirstOrDefault();
        if (flavors.Count > 0) Log.Trace($"flavors: {string.Join(", ", flavors.Select(f => f.Key))}");
    }

    async Task RefreshAll()
    {
        var flavor = CurrentFlavor;
        if (flavor == null)
        {
            SummaryText.Text = "No game version found in this folder.";
            AddonList.ItemsSource = null;
            ProfileList.ItemsSource = null;
            return;
        }

        StatusText.Text = $"Scanning {flavor.DisplayName}...";
        var (state, running) = await Task.Run(() => (LiveScanner.Scan(flavor.Path), WowInstall.RunningIn(flavor.Path)));
        StatusText.Text = "";

        string Stat(Category c) => $"{state.Stats[c].Files} files, {LiveScanner.FormatBytes(state.Stats[c].Bytes)}";
        AddonsCheck.Content = $"Addons  ({state.Addons.Count} folders, {Stat(Category.Addons)})";
        VarsCheck.Content = $"Addon vars  ({Stat(Category.AddonVars)})";
        SettingsCheck.Content = $"Game settings  ({Stat(Category.GameSettings)})";
        SummaryText.Text = $"{flavor.Path}\n{state.Accounts} account folder(s), {state.Characters} character(s)";
        AddonList.ItemsSource = state.Addons
            .Select(a => new AddonRow(a.Title, a.Version, a.IsLink ? a.Folder + "  (link)" : a.Folder))
            .ToList();

        RunningText.Text = running != null ? $"WoW is running ({running}), close it before swapping" : "";

        RefreshProfiles();
    }

    void RefreshProfiles()
    {
        if (CurrentFlavor is not { } flavor) return;
        var active = store.GetActive(flavor.Key);
        ActiveText.Text = active != null ? $"Last swapped to / saved as: {active}" : "No profile swapped in yet";
        ProfileList.ItemsSource = store.List(flavor.Key).Select(p => new ProfileRow(
            p.Name,
            string.Join(", ", p.Manifest.Categories.Select(FileClassifier.Label)),
            p.Manifest.Created.ToString("yyyy-MM-dd HH:mm"),
            LiveScanner.FormatBytes(p.Manifest.TotalBytes),
            p)).ToList();
    }

    // runs work off the ui thread, locks the window, reports errors
    async Task<bool> RunBusy(string what, Action<IProgress<string>> work)
    {
        MainArea.IsEnabled = false;
        var progress = new Progress<string>(s => StatusText.Text = s);
        try
        {
            StatusText.Text = what;
            await Task.Run(() => work(progress));
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"{what} failed: {ex.Message}");
            Log.Trace(ex.ToString());
            MessageBox.Show(this, ex.Message, "Silhouette", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            StatusText.Text = "";
            MainArea.IsEnabled = true;
        }
    }

    async void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentFlavor is not { } flavor) return;
        var cats = SelectedCategories();
        var name = ProfileStore.SanitizeName(NameBox.Text);
        if (name.Length == 0) { MessageBox.Show(this, "Type a profile name first, like TV or Desktop.", "Silhouette"); return; }
        if (name.StartsWith(ProfileStore.BackupPrefix)) { MessageBox.Show(this, $"Names starting with {ProfileStore.BackupPrefix} are reserved for backups.", "Silhouette"); return; }
        if (cats.Count == 0) { MessageBox.Show(this, "Check at least one of Addons, Addon vars or Game settings.", "Silhouette"); return; }
        if (store.Exists(flavor.Key, name) &&
            MessageBox.Show(this, $"'{name}' already exists. Replace it with what's live now?", "Silhouette", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        if (await RunBusy($"Saving '{name}'...", p => store.Save(flavor, name, cats, p)))
            RefreshProfiles();
    }

    async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentFlavor is not { } flavor) return;
        var cats = SelectedCategories();
        if (cats.Count == 0) { MessageBox.Show(this, "Check at least one category to export.", "Silhouette"); return; }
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

    async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Silhouette export (*.zip)|*.zip" };
        if (dlg.ShowDialog(this) != true) return;
        ProfileInfo? imported = null;
        if (!await RunBusy("Importing...", p => imported = store.Import(dlg.FileName, p)) || imported == null) return;

        if (CurrentFlavor?.Key != imported.Manifest.Flavor)
        {
            var match = (FlavorBox.ItemsSource as List<Flavor>)?.FirstOrDefault(f => f.Key == imported.Manifest.Flavor);
            if (match != null) FlavorBox.SelectedItem = match;
            else Log.Warn($"Imported into '{imported.Manifest.Flavor}', which isn't installed in this WoW folder. It's saved under {store.FlavorDir(imported.Manifest.Flavor)}.");
        }
        RefreshProfiles();
        MessageBox.Show(this, $"Imported as '{imported.Name}'. Select it and hit Swap to apply it.", "Silhouette");
    }

    async void Swap_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentFlavor is not { } flavor || ProfileList.SelectedItem is not ProfileRow row) return;
        var cats = SelectedCategories().Where(row.Info.Manifest.Categories.Contains).ToList();
        if (cats.Count == 0)
        {
            MessageBox.Show(this, "That profile doesn't have any of the checked categories.", "Silhouette");
            return;
        }

        var what = string.Join(", ", cats.Select(FileClassifier.Label));
        var msg = $"Swap {flavor.DisplayName} to '{row.Name}'?\n\nThis overwrites: {what}\n" +
                  (cats.Contains(Category.Addons) ? "Addons not in the profile are removed from Interface\\AddOns.\n" : "") +
                  "\nWhat's live now gets backed up first as a _backup profile, so you can swap back.";
        if (MessageBox.Show(this, msg, "Silhouette", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        if (await RunBusy($"Swapping to '{row.Name}'...", p => store.Apply(flavor, row.Name, cats, p)))
            await RefreshAll();
    }

    void ProfileList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => Swap_Click(sender, e);

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        string? dir = ProfileList.SelectedItem is ProfileRow row ? row.Info.Path
            : CurrentFlavor is { } f ? store.FlavorDir(f.Key) : settings.ProfilesRoot;
        if (dir == null) return;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentFlavor is not { } flavor || ProfileList.SelectedItem is not ProfileRow row) return;
        if (MessageBox.Show(this, $"Delete saved profile '{row.Name}'? The live game folder isn't touched.", "Silhouette",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        try { store.Delete(flavor.Key, row.Name); }
        catch (Exception ex) { Log.Error($"Delete failed: {ex.Message}"); }
        RefreshProfiles();
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAll();

    async void FlavorBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || CurrentFlavor is not { } flavor) return;
        settings.LastFlavor = flavor.Key;
        settings.Save();
        await RefreshAll();
    }

    void Category_Changed(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        settings.Categories = SelectedCategories();
        settings.Save();
    }

    async void BrowseWow_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Pick the World of Warcraft folder (the one with _retail_ in it)" };
        if (dlg.ShowDialog(this) != true) return;
        await SetWowRoot(dlg.FolderName);
    }

    async void WowRootBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (WowRootBox.Text != settings.WowRoot) await SetWowRoot(WowRootBox.Text);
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
        loading = true;
        LoadFlavors();
        loading = false;
        if (CurrentFlavor == null) Log.Warn($"No game versions (_retail_, _beta_, ...) found in {path}");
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
}
