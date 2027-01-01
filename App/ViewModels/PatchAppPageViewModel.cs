using MelonLoader.Installer.Core;
using MelonLoader.Installer.Core.Inputs;
using MelonLoader.Installer.Core.Mods;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace MelonLoader.Installer.App.ViewModels;

public class PatchAppPageViewModel : BindableObject
{
    private static readonly UnityApplicationFinder.Data _dummyAppData = new("No app selected.", "Please choose one from the apps tab.", UnityApplicationFinder.Status.Unpatched, UnityApplicationFinder.Source.None, [], null);
    private static UnityApplicationFinder.Data? _currentAppData;

    public static UnityApplicationFinder.Data CurrentAppData => _currentAppData ?? _dummyAppData;

    /// <summary>
    /// Selects the app to patch. Refused while a patch is running.
    /// </summary>
    public static bool TrySelectApp(UnityApplicationFinder.Data data)
    {
        if (PatchCoordinator.IsBusy)
        {
            _ = PopupHelper.Toast("Currently patching, cannot change apps.");
            return false;
        }

        // A mod's page would still be about the previous game
        if (_currentAppData != data)
            _ = Shell.Current.CloseOpenedPages(nameof(Views.ModsPage));

        _currentAppData = data;
        return true;
    }

    /// <summary>
    /// Advanced patch options. Kept for the whole session so several apps can be patched with the same build.
    /// </summary>
    public static PatchOptions Options { get; internal set; } = PatchOptions.Default;

    private static readonly TimeSpan _catalogLifetime = TimeSpan.FromMinutes(10);
    private static (DateTime Fetched, IReadOnlyList<MelonDataBuild> Builds)? _catalog;
    private static bool _nightlyWarningShown;

    private bool _advancedExpanded;
    private bool _permissionsExpanded;
    private bool _syncingPermissions;
    private bool _addingPlugin;
    private GamePreset _preset = GamePreset.None;
    private string _presetPackage = "";

    /// <summary>
    /// One checkbox per optional game permission.
    /// </summary>
    public ObservableCollection<PermissionChoice> PermissionChoices { get; } = [];

    /// <summary>
    /// Plugins (custom patches) the next patch will run.
    /// </summary>
    public ObservableCollection<PluginItem> Plugins { get; } = [];

    /// <summary>
    /// Plugins the mod index recommends for this game that aren't added yet.
    /// </summary>
    public ObservableCollection<PresetPluginItem> PresetPlugins { get; } = [];
    public bool HasPresetPlugins => PresetPlugins.Count > 0;
    public string PluginsText => Plugin.Loaded.Count == 0 ? "None added" : $"{Plugin.Loaded.Count} added";

    public ICommand PatchTappedCommand { get; }
    public ICommand CustomPatchCommand { get; }
    public ICommand RestoreTappedCommand { get; }
    public ICommand ToggleAdvancedCommand { get; }
    public ICommand ChooseMelonDataCommand { get; }
    public ICommand ChooseUnityDependenciesCommand { get; }
    public ICommand ResetOptionsCommand { get; }

    public bool AdvancedExpanded
    {
        get => _advancedExpanded;
        set
        {
            if (_advancedExpanded == value)
                return;
            _advancedExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AdvancedHeader));
        }
    }

    public bool PermissionsExpanded
    {
        get => _permissionsExpanded;
        set
        {
            if (_permissionsExpanded == value)
                return;
            _permissionsExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PermissionsChevron));
        }
    }

    public string PermissionsChevron => PermissionsExpanded ? "▴" : "▾";
    public string PermissionsText => Options.PermissionsDescription;
    public ICommand TogglePermissionsCommand { get; }
    public ICommand ToggleSkipSigningCommand { get; }

    public bool SkipSigning
    {
        get => Options.SkipSigning;
        set
        {
            if (Options.SkipSigning == value)
                return;
            SetOptions(Options with { SkipSigning = value });
        }
    }

    public string AdvancedHeader => $"{(AdvancedExpanded ? "▾" : "▸")} Advanced options{(HasCustomOptions ? " (customized)" : "")}{(HasPresetPlugins ? $" · {PresetPlugins.Count} recommended {(PresetPlugins.Count == 1 ? "patch" : "patches")}" : "")}";
    public string PatchButtonText => HasCustomOptions ? "Patch (custom options)" : "Patch";
    public string MelonDataText => Options.UsesGameVersion && GameVersion != null ? $"{GameVersion} (set for this game)" : Options.MelonDataDescription;
    private string? GameVersion => _preset.LemonVersion == null ? null : MelonDataCatalog.Describe(_preset.LemonVersion);
    public string UnityDependenciesText => Options.UnityDependenciesDescription;
    public bool HasCustomOptions => !Options.IsDefault || Plugin.Loaded.Count > 0;

    public PatchAppPageViewModel()
    {
        PatchTappedCommand = new Command(async () => await DoPatch());
        CustomPatchCommand = new Command(async () => { await SelectCustomPatch(); RefreshPlugins(); });
        RestoreTappedCommand = new Command(async () => await RestoreUnpatchedAPK());
        ToggleAdvancedCommand = new Command(() => AdvancedExpanded = !AdvancedExpanded);
        ChooseMelonDataCommand = new Command(async () => await ChooseMelonData());
        ChooseUnityDependenciesCommand = new Command(async () => await ChooseUnityDependencies());
        ResetOptionsCommand = new Command(() => { Plugin.ClearPlugins(); SetOptions(PatchOptions.Default); RefreshPlugins(); });
        TogglePermissionsCommand = new Command(() => PermissionsExpanded = !PermissionsExpanded);
        ToggleSkipSigningCommand = new Command(() => SkipSigning = !SkipSigning);
#if DEBUG
        DebugHooks.RefreshPlugins = RefreshPlugins;
        DebugHooks.AddRecommendedPlugin = repo => AddPresetPlugin(_preset.Plugins.First(p => p.Repo == repo));
        DebugHooks.ExpandOptions = () => MainThread.BeginInvokeOnMainThread(() => AdvancedExpanded = PermissionsExpanded = true);
#endif

        foreach (GamePermission permission in GamePermissions.Optional)
        {
            PermissionChoice choice = new(permission);
            choice.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PermissionChoice.IsSelected) && !_syncingPermissions)
                    SetOptions(Options with { Permissions = PermissionChoices.Where(c => c.IsSelected).Select(c => c.Permission.Id).ToHashSet() });
            };
            PermissionChoices.Add(choice);
        }

        SyncPermissionChoices();
    }

    private void SyncPermissionChoices()
    {
        _syncingPermissions = true;
        foreach (PermissionChoice choice in PermissionChoices)
            choice.IsSelected = Options.EffectivePermissions.Contains(choice.Permission.Id);
        _syncingPermissions = false;
    }

    /// <summary>
    /// Rebuilds the plugin list; call when the page appears (plugins are cleared when an APK file is picked).
    /// </summary>
    public void RefreshPlugins()
    {
        string package = CurrentAppData.PackageName;
        Plugins.Clear();
        foreach (Plugin plugin in Plugin.Loaded)
        {
            string detail = string.IsNullOrEmpty(package) || CurrentAppData.Source == UnityApplicationFinder.Source.None
                ? $"For {string.Join(", ", plugin.CompatiblePackages)}"
                : plugin.CompatiblePackages.Contains(package) ? "Applies to this game"
                : $"Doesn't apply to this game (made for {string.Join(", ", plugin.CompatiblePackages)})";
            Plugins.Add(new PluginItem(plugin.Name, detail, new Command(() =>
            {
                Plugin.RemovePlugin(plugin.Name);
                AppLog.Info($"Removed plugin {plugin.Name}");
                RefreshPlugins();
            })));
        }

        PresetPlugins.Clear();
        foreach (ModPluginConfig plugin in _preset.Plugins.Where(p => !GamePresets.IsAdded(p)))
        {
            string detail = plugin.Description == null ? plugin.Repo : $"{plugin.Description}\n{plugin.Repo}";
            PresetPlugins.Add(new PresetPluginItem(plugin.DisplayName, detail, new Command(async () => await AddPresetPlugin(plugin))));
        }

        OnPropertyChanged(nameof(HasPresetPlugins));
        OnPropertyChanged(nameof(PluginsText));
        OnPropertyChanged(nameof(HasCustomOptions));
        OnPropertyChanged(nameof(AdvancedHeader));
        OnPropertyChanged(nameof(PatchButtonText));
    }

    /// <summary>
    /// Looks up what the mod index sets for the selected game; call when the page appears.
    /// </summary>
    public async Task<GamePreset> LoadPresetAsync()
    {
        string package = CurrentAppData.Source == UnityApplicationFinder.Source.None ? "" : CurrentAppData.PackageName;
        if (_presetPackage != package)
        {
            _presetPackage = package;
            ShowPreset(GamePreset.None);
        }

        GamePreset preset = await GamePresets.GetAsync(package);
        if (_presetPackage == package)
            ShowPreset(preset);
        return preset;
    }

    private void ShowPreset(GamePreset preset)
    {
        _preset = preset;
        OnPropertyChanged(nameof(MelonDataText));
        RefreshPlugins();
    }

    private async Task AddPresetPlugin(ModPluginConfig plugin)
    {
        if (_addingPlugin)
            return;
        if (PatchCoordinator.IsBusy)
        {
            await PopupHelper.Toast("Already patching or restoring, you cannot work on multiple apps at once.");
            return;
        }

        _addingPlugin = true;
        try
        {
            if (!await PopupHelper.TwoAnswerQuestion($"This downloads the latest release of {plugin.Repo} from GitHub. Custom patches run code inside the installer, so only add ones you trust.", $"Add {plugin.DisplayName}?", "Add", "Cancel"))
                return;
            await GamePresets.AddPluginAsync(plugin);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Couldn't add the plugin from {plugin.Repo}", ex);
            await PopupHelper.Alert(ex.Message, $"Couldn't add {plugin.DisplayName}");
        }
        finally
        {
            _addingPlugin = false;
        }
        RefreshPlugins();
    }

    public record PluginItem(string Name, string Detail, ICommand RemoveCommand);
    public record PresetPluginItem(string Name, string Detail, ICommand AddCommand);

    public class PermissionChoice(GamePermission permission) : BindableObject
    {
        private bool _isSelected;

        public GamePermission Permission { get; } = permission;
        public string Name => Permission.Name;
        public string Description => Permission.Runtime ? $"{Permission.Description} The game or mod still has to ask for it." : Permission.Description;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                    return;
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    private void SetOptions(PatchOptions options)
    {
        Options = options;
        AppLog.Info($"Patch options: MelonLoader = {options.MelonDataDescription}; Unity dependencies = {options.UnityDependenciesDescription}; Signing = {options.SigningDescription}");
        OnPropertyChanged(nameof(AdvancedHeader));
        OnPropertyChanged(nameof(PatchButtonText));
        OnPropertyChanged(nameof(MelonDataText));
        OnPropertyChanged(nameof(UnityDependenciesText));
        OnPropertyChanged(nameof(HasCustomOptions));
        OnPropertyChanged(nameof(PermissionsText));
        OnPropertyChanged(nameof(SkipSigning));
        SyncPermissionChoices();
    }

    /// <summary>
    /// Releases and nightlies, cached for a few minutes. Empty if GitHub can't be reached.
    /// </summary>
    public static async Task<IReadOnlyList<MelonDataBuild>> GetMelonBuildsAsync()
    {
        if (_catalog is { } cached && DateTime.UtcNow - cached.Fetched < _catalogLifetime)
            return cached.Builds;

        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
            Task<IReadOnlyList<MelonDataBuild>> releases = MelonDataCatalog.GetReleasesAsync(LemonDownloads.SharedClient, timeout.Token);
            Task<IReadOnlyList<MelonDataBuild>> nightlies = MelonDataCatalog.GetNightliesAsync(LemonDownloads.SharedClient, cancellationToken: timeout.Token);
            List<MelonDataBuild> builds = [.. await releases, .. await nightlies];
            _catalog = (DateTime.UtcNow, builds);
            return builds;
        }
        catch (Exception ex)
        {
            AppLog.Error("Couldn't list MelonLoader builds", ex);
            return [];
        }
    }

    private async Task ChooseMelonData()
    {
        IReadOnlyList<MelonDataBuild> builds = await GetMelonBuildsAsync();

        // The first ones aren't in builds
        List<string> labels = GameVersion == null ? ["Latest release (default)"] : [$"{GameVersion} (default for this game)", "Latest release"];
        int firstBuild = labels.Count;
        labels.AddRange([.. builds.Select(b => b.DisplayName), "Local melon_data zip..."]);
        string title = builds.Count == 0 ? "MelonLoader version (couldn't reach GitHub)" : "MelonLoader version";

        int choice = await PopupHelper.Choose(title, labels);
        if (choice < 0)
            return;

        if (choice < firstBuild)
            SetOptions(Options with { MelonBuild = null, MelonDataFile = null, LatestRelease = choice == 1 });
        else if (choice == labels.Count - 1)
            await ChooseLocalMelonData();
        else
        {
            MelonDataBuild build = builds[choice - firstBuild];
            if (build.Kind == MelonDataKind.Nightly && !_nightlyWarningShown)
            {
                if (!await PopupHelper.TwoAnswerQuestion("Nightly builds are automatic builds of MelonLoader's development branches. They are untested and may not work at all. Use one?", "Nightly Build", "Use It", "Cancel"))
                    return;
                _nightlyWarningShown = true;
            }

            SetOptions(Options with { MelonBuild = build, MelonDataFile = null, LatestRelease = false });
        }
    }

    private async Task ChooseLocalMelonData()
    {
        FileResult? result = await PickFile(new()
        {
            { DevicePlatform.Android, new[] { "application/zip" } },
            { DevicePlatform.WinUI, new[] { ".zip" } }
        });
        if (result == null)
            return;

        PackageInspection inspection = await Task.Run(() => MelonDataPackage.Inspect(result.FullPath, FileSystem.Current.CacheDirectory));
        if (!inspection.IsValid)
        {
            await PopupHelper.Toast(inspection.Summary);
            return;
        }

        AppLog.Info($"Selected local MelonLoader data [ {result.FullPath} ]: {inspection.Summary}");
        SetOptions(Options with { MelonBuild = null, MelonDataFile = result.FullPath, LatestRelease = false });
    }

    private async Task ChooseUnityDependencies()
    {
        int choice = await PopupHelper.Choose("Unity dependencies", ["Automatic (default)", "Local zip or libunity.so..."]);
        if (choice == 0)
            SetOptions(Options with { UnityDependenciesFile = null });
        else if (choice == 1)
            await ChooseLocalUnityDependencies();
    }

    private async Task ChooseLocalUnityDependencies()
    {
        // .so files have no useful MIME type, so allow anything on Android and check the content instead
        FileResult? result = await PickFile(new()
        {
            { DevicePlatform.Android, new[] { "*/*" } },
            { DevicePlatform.WinUI, new[] { ".zip", ".so" } }
        });
        if (result == null)
            return;

        PackageInspection inspection = await Task.Run(() => UnityDependencyPackage.Inspect(result.FullPath, FileSystem.Current.CacheDirectory));
        if (!inspection.IsValid)
        {
            await PopupHelper.Toast(inspection.Summary);
            return;
        }

        AppLog.Info($"Selected local Unity dependencies [ {result.FullPath} ]: {inspection.Summary}");
        await PopupHelper.Toast($"Using {inspection.Summary}.", CommunityToolkit.Maui.Core.ToastDuration.Short);
        SetOptions(Options with { UnityDependenciesFile = result.FullPath });
    }

    internal static async Task<FileResult?> PickFile(Dictionary<DevicePlatform, IEnumerable<string>> types)
    {
        try
        {
            return await FilePicker.Default.PickAsync(new PickOptions() { FileTypes = new FilePickerFileType(types) });
        }
        catch (Exception ex)
        {
            AppLog.Error("File picker failed", ex);
            await PopupHelper.Toast("Couldn't open the file picker.");
            return null;
        }
    }

    private static async Task SelectCustomPatch()
    {
        if (PatchCoordinator.IsBusy)
        {
            await PopupHelper.Toast("Already patching or restoring, you cannot work on multiple apps at once.");
            return;
        }

        FileResult? result = await PickFile(new()
        {
            { DevicePlatform.Android, new[] { "*/*" } },
            { DevicePlatform.WinUI, new[] { ".dll" } }
        });

        if (result == null)
            return;

        if (!result.FileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            await PopupHelper.Toast("Please select a .dll file.");
            return;
        }

        if (!File.Exists(result.FullPath))
        {
            await PopupHelper.Toast("Selected file does not exist.");
            return;
        }

        Plugin[]? loaded = Plugin.LoadPlugin(result.FullPath, AppLog.Logger);
        if (loaded == null)
        {
            await PopupHelper.Toast("Selected file is not a valid LemonLoader plugin.");
            return;
        }

        AppLog.Info($"Added plugin(s) from {result.FileName}: {string.Join(", ", loaded.Select(p => p.Name))}");
        await PopupHelper.Toast($"Added {string.Join(", ", loaded.Select(p => p.Name))}.");
    }

    private static async Task DoPatch()
    {
        if (_currentAppData == null)
        {
            await PopupHelper.Toast("No app selected.", CommunityToolkit.Maui.Core.ToastDuration.Short);
            return;
        }

        await PatchCoordinator.PatchAsync(_currentAppData, Options);
    }

    private static async Task RestoreUnpatchedAPK()
    {
        if (_currentAppData == null)
        {
            await PopupHelper.Toast("No app selected.", CommunityToolkit.Maui.Core.ToastDuration.Short);
            return;
        }

        await PatchCoordinator.RestoreAsync(_currentAppData);
    }
}
