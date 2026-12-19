# Silhouette - WoW Profile Manager

Save, swap, export and import World of Warcraft addon/settings profiles. Keep a "TV" setup and a "Desktop" setup and flip between them.

![Current page, live game folder and addon list](docs/current.png)

## Install

Grab `Silhouette-Setup-<version>.exe` from [Releases](../../releases). It installs per-user by default (no admin prompt) and is self-contained, so no .NET install is needed. Uninstalling leaves your saved profiles (`Documents\Silhouette`) and settings (`%AppData%\Silhouette`) alone.

## Run

- Published exe: `publish\Silhouette.exe` (needs the .NET 8 desktop runtime)
- From source: `dotnet run --project src\Silhouette.App`
- Tests: `dotnet test`

## What it does

Pick the game version and the profile at the top of the window. Every `_something_` folder with a game in it shows up as a version, so retail, beta, ptr, classic and whatever comes next all work. Picking a profile asks first, then swaps to it.

A profile holds any mix of these:

| Part | Files (relative to `_retail_` etc) |
|---|---|
| Addons | `Interface\AddOns\*`, per-character `AddOns.txt` (enabled list), `WTF\SavedVariables\Blizzard_AddOnList.lua` |
| Addon settings | `WTF\Account\*\SavedVariables\*`, per-character `SavedVariables\*` |
| Game settings | `WTF\Config.wtf`, account/character `*.wtf` and `*.txt` caches (config, bindings, macros, edit mode, layout, chat), `WTF\SavedVariables\Blizzard_*` |

`.old` and `.bak` files and a few machine-specific files (`gamecontrollerdb.txt`, `GamePadConfig_Default.json`, `shop2-pending-orders.txt`) are never saved.

**Current** shows the live game folder and its addons.

- **Save as**: copies the ticked parts to `<profiles>\<version>\<name>\`. The default is `Documents\Silhouette\retail\TV\`.
- **Create > New**: starts a new profile from scratch and switches to it. Whatever isn't ticked under Keep existing is cleared from the live folder, so ticking nothing is like a fresh install. The new profile contains all three parts.
- **Create > Import zip**: turns an export into a saved profile under the version it came from, with just the parts you tick. Nothing live changes until you swap to it.
- **Export zip**: the ticked parts from the live folder, plus a `manifest.json`.
- **Sync settings with Blizzard**: see below.

![Create profile dialog](docs/create.png)

**Profiles** lists what's saved, what each one contains, and has Swap, Open folder and Delete. **Settings** has the folders and the log.

![Profiles page](docs/profiles.png)

### What a swap does

The profile decides. Every part it contains is cleared from the live folder and replaced. Parts it doesn't contain are left alone. So a profile saved with only Addon settings and Game settings (say, TV and Desktop) swaps those and keeps your addons as they are.

![Swap dialog, settings replaced and addons left alone](docs/swap.png)

- Cleared means cleared: a character or addon that isn't in the profile loses its settings for that part.
- What gets replaced is backed up first as `_backup-<timestamp>`, which you can swap back to. The newest 10 backups are kept.
- Blocked while that version of WoW is running.

Profile layout: `<name>\manifest.json` + `<name>\files\<same paths as under _retail_>`.

Settings: `%AppData%\Silhouette\settings.json`. Logs: `%AppData%\Silhouette\logs\`.

## Things to know

- **Server sync.** Blizzard keeps a copy of keybinds, macros, chat and other settings and can put them back at login. Unticking Sync settings with Blizzard sets `synchronizeConfig`, `synchronizeBindings`, `synchronizeMacros` and `synchronizeChatFrames` to 0 in that version's `Config.wtf`. It stays how you set it when you swap. Players report mixed results with these and I haven't tested them in game yet.
- **Profiles don't update themselves.** Changes you make in game go into a profile when you use Save as with its name.
- **Linked addon folders** (junctions/symlinks, e.g. dev folders): swapping Addons removes the link only and never touches the target. The profile's real copy of that addon goes in its place.
- **Git repos in the addons folder**: `.git` isn't saved in profiles or backups, so clearing leaves it where it is.
- **Network drives** work for the profiles folder.
- **Size.** The Addons part can be big (a 786-addon beta install is ~3.9 GB), and every swap that includes Addons makes a backup of that size first.
