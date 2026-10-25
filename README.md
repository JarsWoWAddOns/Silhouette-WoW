# Silhouette - WoW Profile Manager

Save, swap, export and import World of Warcraft addon/settings profiles. Keep a "TV" setup and a "Desktop" setup and flip between them.

## Install

Grab `Silhouette-Setup-<version>.exe` from [Releases](../../releases). It installs per-user by default (no admin prompt) and is self-contained, so no .NET install is needed. Uninstalling leaves your saved profiles (`Documents\Silhouette`) and settings (`%AppData%\Silhouette`) alone.

## Run

- Published exe: `publish\Silhouette.exe` (needs the .NET 8 desktop runtime)
- From source: `dotnet run --project src\Silhouette.App`
- Tests: `dotnet test`

## What it does

Pick the WoW folder (auto-detected) and a game version. Every `_something_` folder with a game in it shows up, so retail, beta, ptr, classic and whatever comes next all work.

| Checkbox | Files (relative to `_retail_` etc) |
|---|---|
| Addons | `Interface\AddOns\*`, per-character `AddOns.txt` (enabled list), `WTF\SavedVariables\Blizzard_AddOnList.lua` |
| Addon vars | `WTF\Account\*\SavedVariables\*`, per-character `SavedVariables\*` |
| Game settings | `WTF\Config.wtf`, account/character `*.wtf` and `*.txt` caches (config, bindings, macros, edit mode, layout, chat), `WTF\SavedVariables\Blizzard_*` |

`.old` and `.bak` files and a few machine-specific files (`gamecontrollerdb.txt`, `GamePadConfig_Default.json`, `shop2-pending-orders.txt`) are never saved.

- **Save as**: copies the checked categories from the live game folder to `<profiles>\<version>\<name>\`. The default is `Documents\Silhouette\retail\TV\`.
- **Swap to selected**: writes a saved profile over the live game folder, for the checked categories only.
  - `Interface\AddOns` is mirrored, so addons not in the profile are removed.
  - WTF files are overlaid, so characters not in the profile keep their settings.
  - What's live first gets backed up as `_backup-<timestamp>`, which you can swap back to. The newest 10 backups are kept.
  - Blocked while that version of WoW is running.
- **Export zip**: the checked categories from the live folder, plus a `manifest.json`.
- **Import zip**: turns an export into a saved profile under the version it came from. Only recognised WoW paths are extracted.

Profile layout: `<name>\manifest.json` + `<name>\files\<same paths as under _retail_>`.

Settings: `%AppData%\Silhouette\settings.json`. Logs: `%AppData%\Silhouette\logs\`.

## Things to know

- **Server sync.** Retail syncs some settings to Blizzard's servers (keybinds, macros, account CVars, edit mode). A swapped-in local copy can be overwritten at login if the server copy is newer. If a swap doesn't stick, turn off the sync CVars (`synchronizeSettings`, `synchronizeBindings`, `synchronizeMacros`, `synchronizeConfig`), or change those settings in game after swapping. The CVar names are unverified for 12.x.
- **Linked addon folders** (junctions/symlinks, e.g. dev folders): swapping Addons removes the link only and never touches the target. The profile's real copy of that addon goes in its place.
- **Size.** The Addons category can be big (a 786-addon beta install is ~3.9 GB), and every swap that includes Addons makes a backup of that size first.
