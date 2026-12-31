using MelonLoader.Installer.App.ViewModels;
using MelonLoader.Installer.Core;
using MelonLoader.Installer.Core.Mods;
using System.Text.Json;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// Everything known about the mods of one game on one device.
/// </summary>
public sealed class GameMods
{
    public required UnityApplicationFinder.Data App { get; init; }
    public required IModStorage Storage { get; init; }

    /// <summary>Where the mods are, for the user.</summary>
    public required string Location { get; init; }
    public string? GameVersion { get; init; }
    public required ModCatalog Catalog { get; init; }
    public required IReadOnlyList<ModSourceResult> Sources { get; init; }
    public required IReadOnlyList<ModIndexResult> Indexes { get; init; }
    public bool InIndex => Indexes.Any(i => i.Game != null);

    public InstalledMods Installed { get; set; } = new();
    public IReadOnlyList<string> ManualFiles { get; set; } = [];

    /// <summary>Why the installed mods couldn't be read. Nothing can be changed then.</summary>
    public string? InstalledProblem { get; set; }

    public InstalledMod? FindInstalled(string id) => Installed.Mods.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    public IReadOnlyList<ModEntry> Updates => Installed.Mods.Select(Catalog.FindUpdate).OfType<ModEntry>().DistinctBy(m => m.Id).ToList();
}

/// <param name="Game">What it says about the current game, or null if it doesn't have it.</param>
/// <param name="Problem">Why it couldn't be loaded.</param>
public sealed record ModIndexResult(string Location, ModGame? Game, string? Problem)
{
    public bool IsDefault => Location == ModIndexClient.DefaultLocation;
    public string Name => IsDefault ? "LemonLoader" : Location.Replace("https://", "").TrimEnd('/');
}

/// <summary>
/// Loads a game's mods and runs one install or removal at a time.
/// </summary>
public static class ModManager
{
    private const string AddedIndexesKey = "mod_indexes";
    private const string DefaultIndexOffKey = "mod_index_default_off";
    private const string LocalSourcePrefix = "local-";

    /// <summary>
    /// Raised on the UI thread when <see cref="Current"/> or what's installed changed.
    /// </summary>
    public static event Action? Changed;

    public static GameMods? Current { get; private set; }
    public static ModJob Job { get; } = new();

    /// <summary>
    /// Whether LemonLoader's own index is used. Turning it off allows trying out a changed copy of it.
    /// </summary>
    public static bool UsesDefaultIndex
    {
        get => !Preferences.Default.Get(DefaultIndexOffKey, false);
        set => Preferences.Default.Set(DefaultIndexOffKey, !value);
    }

    /// <summary>
    /// URLs or folders of the indexes the user added. They're used for every game.
    /// </summary>
    public static IReadOnlyList<string> AddedIndexes
    {
        get => Preferences.Default.Get(AddedIndexesKey, "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        private set => Preferences.Default.Set(AddedIndexesKey, string.Join('\n', value));
    }

    /// <summary>All indexes in use. Where they disagree, earlier ones win.</summary>
    public static IReadOnlyList<string> Indexes => UsesDefaultIndex ? [ModIndexClient.DefaultLocation, .. AddedIndexes] : AddedIndexes;

#if DEBUG
    /// <summary>Folder used instead of a device, to test the pages without one.</summary>
    public static string? DebugFolder { get; set; }
#endif

    public static bool IsLocal(ModSourceConfig source) => source.Id.StartsWith(LocalSourcePrefix, StringComparison.Ordinal);

    /// <summary>
    /// Loads <paramref name="app"/>'s mods into <see cref="Current"/>. Problems with single parts end up in the result.
    /// </summary>
    public static async Task LoadAsync(UnityApplicationFinder.Data app, bool refresh, CancellationToken cancellationToken)
    {
        GameMods mods = await Task.Run(() => LoadInternal(app, refresh, cancellationToken), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Current = mods;
        Changed?.Invoke();
    }

    private static async Task<GameMods> LoadInternal(UnityApplicationFinder.Data app, bool refresh, CancellationToken cancellationToken)
    {
        (IModStorage storage, string location, string? version, bool isQuest) = await OpenAsync(app, cancellationToken);

        (ModGame game, IReadOnlyList<ModIndexResult> indexes) = await LoadGameAsync(app.PackageName, cancellationToken);
        if (game.Name.Length == 0)
            game.Name = app.AppName;

        ModIndexClient client = CreateIndexClient();
        IEnumerable<ModSourceConfig> sources = game.Sources.Concat(LoadUserSources(app.PackageName));
        ModSourceResult[] results = await Task.WhenAll(sources.Select(s =>
            client.GetSourceAsync(s, IsLocal(s) ? null : game.Cache.GetValueOrDefault(s.Id), refresh, cancellationToken)));

        GameMods mods = new()
        {
            App = app,
            Storage = storage,
            Location = location,
            GameVersion = version,
            Catalog = new ModCatalog(game, results, new ModEnvironment(version, ["android", isQuest ? "quest" : "phone"])),
            Sources = results,
            Indexes = indexes,
        };
        await LoadInstalledAsync(mods, cancellationToken);
        return mods;
    }

    /// <summary>
    /// What all indexes together say about a game. Ones that fail are only reported in the results.
    /// </summary>
    internal static async Task<(ModGame Game, IReadOnlyList<ModIndexResult> Indexes)> LoadGameAsync(string packageName, CancellationToken cancellationToken = default)
    {
        ModIndexResult[] indexes = await Task.WhenAll(Indexes.Select(i => LoadIndex(i, packageName, cancellationToken)));
        return (ModGame.Merge(indexes.Where(i => i.Game != null).Select(i => (i.Location, i.Game!)).ToList()), indexes);
    }

    private static async Task<ModIndexResult> LoadIndex(string location, string packageName, CancellationToken cancellationToken)
    {
        try
        {
            return new(location, await CreateIndexClient(location).GetGameAsync(packageName, cancellationToken), null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            AppLog.Error($"Couldn't load the mod index from {location}", ex);
            return new(location, null, ex.Message);
        }
    }

    private static async Task LoadInstalledAsync(GameMods mods, CancellationToken cancellationToken = default)
    {
        try
        {
            InstalledMods installed = await ModInstaller.GetInstalledAsync(mods.Storage, cancellationToken);
            mods.ManualFiles = await ModInstaller.GetManualFilesAsync(mods.Storage, installed, cancellationToken);
            mods.Installed = installed;
            mods.InstalledProblem = null;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            AppLog.Error($"Couldn't read the installed mods of {mods.App.PackageName}", ex);
            mods.InstalledProblem = ex.Message;
        }
    }

    private static async Task<(IModStorage Storage, string Location, string? Version, bool IsQuest)> OpenAsync(UnityApplicationFinder.Data app, CancellationToken cancellationToken)
    {
        string folder = $"/sdcard/MelonLoader/{app.PackageName}";
#if DEBUG
        if (DebugFolder != null)
            return (new LocalModStorage(DebugFolder), DebugFolder, "1.0", true);
#endif
#if ANDROID
        await Task.CompletedTask;
        string? version = Platform.AppContext.PackageManager?.GetPackageInfo(app.PackageName, 0)?.VersionName;
        return (new LocalModStorage(folder), folder, version, IsQuest(Android.OS.Build.Manufacturer));
#else
        var device = ADBManager.PrimaryDevice ?? throw new InvalidOperationException("No ADB device selected.");
        string version = await ADBManager.RunShell($"dumpsys package {app.PackageName} | grep -m1 versionName=", throwOnError: false, device: device, cancellationToken: cancellationToken);
        int start = version.IndexOf("versionName=", StringComparison.Ordinal);
        return (new AdbModStorage(device, folder), $"{folder} on {device.Model}", start < 0 ? null : version[(start + 12)..].Trim(), IsQuest(ADBManager.TryGetProp(device, "ro.product.manufacturer")));
#endif
    }

    private static bool IsQuest(string? manufacturer) => manufacturer?.ToLowerInvariant() is "oculus" or "meta";

    // Asking a source directly doesn't involve an index
    private static ModIndexClient CreateIndexClient(string location = ModIndexClient.DefaultLocation) => new(LemonDownloads.SharedClient, AppPaths.ModCacheDirectory, location, AppLog.Logger);

    // ---- Indexes ----

    /// <summary>
    /// Adds a mod index, after checking that there is one.
    /// </summary>
    /// <returns>What's wrong with it, or null if it was added.</returns>
    public static async Task<string?> AddIndexAsync(string text)
    {
        if (ModIndexClient.ParseLocation(text) is not string location)
            return "Enter the https address of a mod index, or a folder with one.";
        if (location == ModIndexClient.DefaultLocation)
        {
            if (UsesDefaultIndex)
                return "That's LemonLoader's own index, which is already used.";
            UsesDefaultIndex = true;
            return null;
        }
        if (AddedIndexes.Contains(location, StringComparer.OrdinalIgnoreCase))
            return "That index is already added.";

        try
        {
            if (await Task.Run(() => CreateIndexClient(location).CountGamesAsync()) == 0)
                return "There are no games in that index.";
        }
        catch (Exception ex)
        {
            AppLog.Error($"Couldn't add the mod index {location}", ex);
            return ex.Message;
        }
        AddedIndexes = [.. AddedIndexes, location];
        return null;
    }

    public static void RemoveIndex(string location) => AddedIndexes = AddedIndexes.Where(i => i != location).ToList();

    // ---- User sources ----

    private static List<ModSourceConfig> LoadUserSources(string packageName)
    {
        string path = AppPaths.UserModSourcesFor(packageName);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), ModJson.Default.ListModSourceConfig) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Error($"Couldn't read {path}", ex);
            return [];
        }
    }

    private static void SaveUserSources(string packageName, List<ModSourceConfig> sources)
    {
        string path = AppPaths.UserModSourcesFor(packageName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(sources, ModJson.Default.ListModSourceConfig));
        File.Move(path + ".tmp", path, true);
    }

    /// <summary>
    /// Adds a source for the current game, after checking that it works.
    /// </summary>
    /// <returns>What's wrong with it, or null if it was added.</returns>
    public static async Task<string?> AddUserSourceAsync(GameMods mods, ModSourceConfig source)
    {
        string name = source.Type == ModSourceConfig.GitHub ? source.Repo! : source.Community!;
        source.Id = LocalSourcePrefix + string.Concat($"{source.Type}-{name}".ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-'));

        List<ModSourceConfig> sources = LoadUserSources(mods.App.PackageName);
        if (mods.Sources.Select(s => s.Config).Concat(sources).Any(s => s.Type == source.Type && name.Equals(source.Type == ModSourceConfig.GitHub ? s.Repo : s.Community, StringComparison.OrdinalIgnoreCase)))
            return $"{name} is already a source.";

        ModSourceResult result = await Task.Run(() => CreateIndexClient().GetSourceAsync(source, null, refresh: true));
        if (result.State == ModSourceState.Failed)
            return result.Problem;

        sources.Add(source);
        SaveUserSources(mods.App.PackageName, sources);
        return null;
    }

    public static void RemoveUserSource(GameMods mods, ModSourceConfig source)
    {
        List<ModSourceConfig> sources = LoadUserSources(mods.App.PackageName);
        sources.RemoveAll(s => s.Id == source.Id);
        SaveUserSources(mods.App.PackageName, sources);
    }

    // ---- Changing mods ----

    /// <summary>
    /// Installs or updates mods with what they need, after asking about warnings.
    /// </summary>
    public static async Task InstallAsync(GameMods mods, IReadOnlyList<ModEntry> requested)
    {
        ModInstallPlan plan = mods.Catalog.Plan(requested, mods.Installed);
        if (await IsBlocked(plan, requested))
            return;

        List<string> concerns = Concerns(plan);
        if (concerns.Count > 0 && !await PopupHelper.TwoAnswerQuestion(string.Join("\n\n", concerns), "Install anyway?", "Install", "Cancel"))
            return;

        string what = plan.Mods.Count == 1 ? plan.Mods[0].Name : $"{plan.Mods.Count} mods";
        await RunAsync(mods, $"Installing {what}", $"Installed {what}", (installer, progress) => installer.InstallAsync(plan.Mods, mods.Catalog.GameName, progress));
    }

    /// <summary>
    /// Installs a .zip or .dll the user picked, with what it needs, after showing what it would do.
    /// </summary>
    public static async Task InstallFileAsync(GameMods mods, string path)
    {
        ModPackage package;
        string? root = null;
        while (true)
        {
            try
            {
                package = await Task.Run(() => ModPackage.Read(path, mods.Catalog.GameName, root));
                break;
            }
            catch (ModFolderException ex) when (root == null)
            {
                int choice = await PopupHelper.Choose($"Which version is for {mods.Catalog.GameName}?", ex.Folders);
                if (choice < 0)
                    return;
                root = ex.Folders[choice];
            }
            catch (Exception ex)
            {
                AppLog.Error($"Couldn't read the mod [ {path} ]", ex);
                await PopupHelper.Alert($"{Path.GetFileName(path)} can't be installed. {ex.Message}", "Can't install");
                return;
            }
        }

        ModEntry entry = mods.Catalog.FromFile(package, mods.Installed);
        ModInstallPlan plan = mods.Catalog.Plan([entry], mods.Installed);
        if (await IsBlocked(plan, [entry]))
            return;

        List<string> about = [];
        if (package.Files.Count > 0)
            about.Add($"Adds {package.Files[0]}{(package.Files.Count > 1 ? $" and {package.Files.Count - 1} more" : "")}.");
        if (mods.Installed.Mods.FirstOrDefault(m => m.Id == entry.Id || entry.Replaces.Contains(m.Id)) is InstalledMod old)
            about.Add($"Replaces {old.Name} {ModItem.Version(old.Version)}.");
        string[] overwritten = mods.ManualFiles.Where(f => package.Files.Contains(f, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (overwritten.Length > 0)
            about.Add($"Overwrites {string.Join(", ", overwritten)}, copied there by hand.");
        if (plan.Mods.Count > 1)
            about.Add($"Also installs {string.Join(", ", plan.Mods.Where(m => m != entry).Select(m => m.Name))}.");
        about.AddRange(Concerns(plan));
        about.Add("Mods run code inside the game. Only install files you trust.");

        string by = package.Author.Length > 0 ? $" by {package.Author}" : "";
        if (await PopupHelper.TwoAnswerQuestion(string.Join("\n\n", about), $"Install {package.Name} {ModItem.Version(package.Version)}{by}?", "Install", "Cancel"))
            await RunAsync(mods, $"Installing {package.Name}", $"Installed {package.Name}", (installer, progress) => installer.InstallAsync(plan.Mods, mods.Catalog.GameName, progress));
    }

    private static async Task<bool> IsBlocked(ModInstallPlan plan, IReadOnlyList<ModEntry> requested)
    {
        if (plan.Mods.FirstOrDefault(m => m.Blocker != null) is not ModEntry blocked)
            return false;
        string need = requested.Contains(blocked) ? "" : " It's needed by what you're installing.";
        await PopupHelper.Alert($"{blocked.Name} can't be installed: {blocked.Blocker!.Text}{need}", "Can't install");
        return true;
    }

    private static List<string> Concerns(ModInstallPlan plan)
    {
        List<string> concerns = plan.Mods.SelectMany(m => m.Warnings.Where(w => w.Level == "warning").Select(w => $"• {m.Name}: {w.Text}")).ToList();
        if (plan.Missing.Count > 0)
            concerns.Add($"• These needed mods weren't found in any source: {string.Join(", ", plan.Missing)}");
        return concerns;
    }

    public static async Task RemoveAsync(GameMods mods, InstalledMod mod)
    {
        string[] dependents = mods.Installed.Mods.Where(m => m != mod && m.Dependencies.Contains(mod.Id, StringComparer.OrdinalIgnoreCase)).Select(m => m.Name).ToArray();
        string note = dependents.Length > 0 ? $"\n\nThese mods need it and may stop working: {string.Join(", ", dependents)}" : "";
        if (await PopupHelper.TwoAnswerQuestion($"Remove {mod.Name}?{note}", "Remove mod", "Remove", "Cancel"))
            await RunAsync(mods, $"Removing {mod.Name}", $"Removed {mod.Name}", (installer, _) => installer.RemoveAsync(mod.Id));
    }

    public static async Task RemoveManualFileAsync(GameMods mods, string path)
    {
        if (await PopupHelper.TwoAnswerQuestion($"Delete {path}? It wasn't installed from here, so it can't be downloaded again.", "Delete file", "Delete", "Cancel"))
            await RunAsync(mods, $"Deleting {path}", $"Deleted {path}", (_, _) => mods.Storage.DeleteAsync([path]));
    }

    private static async Task RunAsync(GameMods mods, string title, string done, Func<ModInstaller, IProgress<ModProgress>, Task> work)
    {
        if (Job.IsRunning || PatchCoordinator.IsBusy)
        {
            await PopupHelper.Toast("Something else is still being installed, try again when it's done.");
            return;
        }
        if (mods.InstalledProblem != null)
        {
            await PopupHelper.Alert(mods.InstalledProblem, "Can't change mods");
            return;
        }

        PatchingConsoleViewModel console = new(title);
        Job.Start(title, console);
        string? problem = null;
        try
        {
            using SessionLogger logger = new("mods", mods.App.PackageName);
            console.Attach(logger);
            await Task.Run(() => logger.WriteHeader("LemonLoader Installer mods", Diagnostics.Collect(mods.App).ToList()));

            try
            {
                ModInstaller installer = new(mods.Storage, LemonDownloads.SharedClient, AppPaths.ModTempDirectory, logger);
                Progress<ModProgress> progress = new(Job.Report);
                await Task.Run(() => work(installer, progress));
                logger.Info(done);
            }
            catch (Exception ex)
            {
                problem = ex.Message;
                logger.Error(title + " failed", ex);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error(title + " failed", ex);
            problem = ex.Message;
        }

        await Task.Run(() => LoadInstalledAsync(mods));
        Job.Finish(problem == null ? done : problem, problem != null);
        console.Complete(problem == null ? new PatchOutcome(true, done) : PatchOutcome.Failed(problem));
        Changed?.Invoke();
    }
}

/// <summary>
/// The running or last finished mod change, shown at the bottom of the mod pages.
/// </summary>
public sealed class ModJob : BindableObject
{
    private PatchingConsoleViewModel? _console;

    public bool IsVisible { get; private set; }
    public bool IsRunning { get; private set; }
    public bool IsFinished => IsVisible && !IsRunning;
    public string Title { get; private set; } = "";
    public string Detail { get; private set; } = "";
    public string Count { get; private set; } = "";
    public double Fraction { get; private set; }

    public Command ShowLogCommand { get; }
    public Command CloseCommand { get; }

    public ModJob()
    {
        ShowLogCommand = new Command(async () =>
        {
            if (_console != null)
                await Shell.Current.Navigation.PushAsync(new Views.PatchingConsolePage(_console));
        });
        CloseCommand = new Command(() => { IsVisible = false; Notify(); });
    }

    internal void Start(string title, PatchingConsoleViewModel console)
    {
        _console = console;
        (IsVisible, IsRunning, Title, Detail, Count, Fraction) = (true, true, title, "Starting", "", 0);
        Notify();
    }

    internal void Report(ModProgress progress)
    {
        // Reports are queued, so the last ones can arrive after the end
        if (!IsRunning)
            return;
        Detail = $"{progress.Action} {progress.Mod}";
        Count = progress.Count > 1 ? $"{progress.Index} / {progress.Count}" : "";
        Fraction = (progress.Index - 1 + progress.Fraction) / progress.Count;
        Notify();
        _console?.SetPhase(Detail);
    }

    internal void Finish(string message, bool failed)
    {
        (IsRunning, Title, Detail, Count) = (false, failed ? "Something went wrong" : message, failed ? message : "Restart the game if it's running.", "");
        Notify();
    }

    private void Notify()
    {
        foreach (string property in new[] { nameof(IsVisible), nameof(IsRunning), nameof(IsFinished), nameof(Title), nameof(Detail), nameof(Count), nameof(Fraction) })
            OnPropertyChanged(property);
    }
}
