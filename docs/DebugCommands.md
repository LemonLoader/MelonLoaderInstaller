# Debug commands
Debug builds can be driven without tapping through the UI. Replies go to `Logs/installer.log` (and logcat tag `LemonDebug` on Android).
- Android: `tools/lemon-debug.sh <serial> <command>`, for example `tools/lemon-debug.sh localhost:5557 patch com.some.game`
- Windows: `MelonLoader.Installer.App.exe --lemon "device <serial>" --lemon "wait 15" --lemon "patch com.some.game"`

## Looking around
- `state`: shows permissions, whether it's busy, the selected app, the number of apps found, the current tab and the last result
- `apps`: lists the Unity apps found, with their package, name, patch status, source and whether there's a backup
- `refresh`: rescans for apps
- `tab <apps|permissions|patcher|mods|devices>`: switches tab
- `select <package>`: selects an app and opens the Patcher tab
- `expand`: opens the Patcher page's advanced options and permission list
- `help`: lists the commands

## Patching
- `patch <package> [options]`: patches an installed app. Options given here only apply to this patch; anything left out uses the Patcher page's advanced options.
- `patchfile <apk path>`: patches a local APK file using the Patcher page's advanced options
- `restore <package>`: restores the unpatched app
- `options [options]`: changes the Patcher page's advanced options
- `options reset`: sets them back to the defaults

### Options for `patch` and `options`
Paths can't contain spaces.
- `melon=default`: the version the mod index sets for the game, or the latest release if it doesn't set one
- `melon=latest`: the latest release
- `melon=nightly`: the newest nightly
- `melon=<tag>`: a specific release
- `melon=<path>`: a local `melon_data` zip
- `deps=<path>`: a local Unity dependencies file
- `perms=default`: the default game permissions
- `perms=none`: no optional permissions
- `perms=<id>,<id>`: only these: `microphone`, `local_network`, `vibration`, `bluetooth`, `camera`, `hand_tracking`, `eye_face_tracking`
- `skipsign=<true|false>`: whether to skip signing the APK

## Mods
These use the selected game. Open the Mods tab once first.
- `mods [installed] [search]`: lists the game's sources and installed mods, and filters the Mods page
- `modsort <downloads|updated|name|author>`: changes the sort order
- `modinstall <id>`: installs a mod
- `modremove <id>`: removes a mod
- `modopen <id>`: opens a mod's page
- `modupdate`: updates all mods
- `modfile <path>`: installs a mod from a `.zip` or `.dll`

### Sources and indexes
Changes to these are saved in the app's settings.
- `modsource <owner/repo>`: adds a GitHub source to the game
- `modsource thunderstore <community>`: adds a Thunderstore source to the game
- `modsources`: opens the sources page
- `modindex add <url|folder>`: adds a mod index
- `modindex remove <url|folder>`: removes a mod index
- `modindex default <on|off>`: turns the default index on or off

## Plugins
- `plugin <path>`: loads a plugin from a file
- `unplugin <name>`: removes a loaded plugin
- `modplugin <owner/repo>`: adds a plugin the mod index recommends for the selected game

## Testing helpers
- `answer <yes|no>`: answers the app's yes/no questions automatically. Any other value goes back to asking.
- `request <AllFilesAccess|LegacyStorage|InstallPackages>`: requests a permission
- `probe <folder>`: checks whether the app can list, read and write a folder
- `modfake <folder> [package] [unpatched]`: selects a made-up game whose mods are in a local folder

## Windows only
- `devices`: lists ADB devices
- `device <serial>`: selects an ADB device
- `wait <seconds>`: pauses before the next `--lemon` command, e.g. while the app list loads

## AutomationIds
The main controls have AutomationIds, which appear as resource-ids in `uiautomator dump`.
- **Apps:** `AppList`, `SelectApkFileButton`, `ModsButton`, and each app's package name
- **Permissions:** `GrantAllFilesAccess`, `GrantLegacyStorage`, `GrantInstallPackages`, `ContinueButton`
- **Patcher:** `SelectedApp`, `PatchButton`, `RestoreButton`, `AdvancedOptionsToggle`
- **Advanced options:** `MelonVersionOption`, `UnityDependenciesOption`, `GamePermissionsOption`, `CustomPatchesOption`, `CustomPatchButton`, `SkipSigningOption`, `SkipSigningSwitch`, `ResetOptions`
- **Mods:** `ModsGame`, `ModSearch`, `ModSortButton`, `ModSourcesButton`, `InstallFileButton`, `UpdateAllButton`, `ModList`, `ModsMessage`, `ModJob`, and each mod's ID
- **Mod page:** `ModDetailsBack`, `ModInstallButton`, `ModRemoveButton`
- **Sources page:** `SourceRepo`, `AddSourceButton`, `AddIndexButton`
- **Patching console:** `ConsoleTitle`, `ConsolePhase`, `ConsoleLog`, `GoBackButton`, `GetModsButton`
- **Devices:** each device's serial
