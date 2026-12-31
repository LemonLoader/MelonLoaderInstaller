using MelonLoader.Installer.Core.Mods;
using System.Windows.Input;

namespace MelonLoader.Installer.App.ViewModels;

public class ModsPageViewModel : BindableObject
{
    private const string SortKey = "mod_sort";
    private static readonly (ModSort Sort, string Name)[] _sorts =
    [
        (ModSort.Downloads, "Most downloads"),
        (ModSort.Updated, "Recently updated"),
        (ModSort.Name, "Name"),
        (ModSort.Author, "Author"),
    ];

    private CancellationTokenSource? _loading;
    private object? _loadedFor;
    private bool _isLoading;
    private bool _showsInstalled;
    private string _search = "";
    private string? _sourceId;
    private ModSort _sort = Enum.TryParse(Preferences.Default.Get(SortKey, ""), out ModSort sort) ? sort : ModSort.Downloads;
    private IDispatcherTimer? _searchTimer;

    public ModJob Job => ModManager.Job;
    private static GameMods? Mods => ModManager.Current;

    public ICommand RefreshCommand { get; }
    public ICommand ShowBrowseCommand { get; }
    public ICommand ShowInstalledCommand { get; }
    public ICommand SourcesCommand { get; }
    public ICommand SortCommand { get; }
    public ICommand UpdateAllCommand { get; }
    public ICommand InstallFileCommand { get; }
    public ICommand MessageCommand { get; }

    public UnityApplicationFinder.Data App => PatchAppPageViewModel.CurrentAppData;

    // Public setter: RefreshView writes to this when the user pulls to refresh
    public bool IsLoading { get => _isLoading; set { if (_isLoading == value) return; _isLoading = value; OnPropertyChanged(); } }

    /// <summary>Whether there are mods to show; otherwise only the message is.</summary>
    public bool IsReady { get; private set; }
    public string Subtitle { get; private set; } = "";
    public string InstalledTab { get; private set; } = "Installed";
    public bool ShowsBrowse => IsReady && !_showsInstalled;
    public bool ShowsInstalled => IsReady && _showsInstalled;
    public Color BrowseColor => TabColor(!_showsInstalled);
    public Color BrowseTextColor => TabTextColor(!_showsInstalled);
    public Color InstalledColor => TabColor(_showsInstalled);
    public Color InstalledTextColor => TabTextColor(_showsInstalled);
    internal static Color TabColor(bool selected) => selected ? Color.FromArgb("#3b4538") : Colors.Transparent;
    internal static Color TabTextColor(bool selected) => Color.FromArgb(selected ? "#fff9bf" : "#a4b0a2");

    public IReadOnlyList<ModItem> Items { get; private set; } = [];
    public IReadOnlyList<SourceChip> Chips { get; private set; } = [];
    public bool HasChips => ShowsBrowse && Chips.Count > 2;
    public string SortText => $"Sort by: {_sorts.First(s => s.Sort == _sort).Name}";
    public string UpdatesText { get; private set; } = "";
    public bool HasUpdates { get; private set; }

    /// <summary>One line above the list about something that didn't work.</summary>
    public string Notice { get; private set; } = "";
    public bool HasNotice => Notice.Length > 0;

    public string MessageTitle { get; private set; } = "";
    public string MessageText { get; private set; } = "";
    public string MessageButton { get; private set; } = "";
    public bool HasMessage => MessageTitle.Length > 0;
    public bool HasMessageButton => MessageButton.Length > 0;
    private Func<Task>? _messageAction;

    public string Search
    {
        get => _search;
        set
        {
            value ??= "";
            if (_search == value)
                return;
            _search = value;
            OnPropertyChanged();

            // Wait for a pause in typing
            if (_searchTimer == null)
            {
                _searchTimer = Dispatcher.CreateTimer();
                _searchTimer.Interval = TimeSpan.FromMilliseconds(250);
                _searchTimer.IsRepeating = false;
                _searchTimer.Tick += (_, _) => Update();
            }
            _searchTimer.Stop();
            _searchTimer.Start();
        }
    }

    public ModsPageViewModel()
    {
        RefreshCommand = new Command(async () =>
        {
            // RefreshView also runs this when a load shows its spinner
            if (_loading == null)
                await LoadAsync(true);
        });
        ShowBrowseCommand = new Command(() => Show(false));
        ShowInstalledCommand = new Command(() => Show(true));
        SourcesCommand = new Command(async () => await OpenSources());
        SortCommand = new Command(async () => await ChooseSort());
        UpdateAllCommand = new Command(async () =>
        {
            if (Mods is GameMods mods)
                await ModManager.InstallAsync(mods, mods.Updates);
        });
        InstallFileCommand = new Command(async () => await InstallFile());
        MessageCommand = new Command(async () => await (_messageAction?.Invoke() ?? Task.CompletedTask));
        ModManager.Changed += Update;

#if DEBUG
        DebugHooks.ShowMods = (installed, search) => { Show(installed); Search = search; };
        DebugHooks.SortMods = SortBy;
#endif
    }

    /// <summary>
    /// Called when the page is shown: loads the selected game unless it already is.
    /// </summary>
    public async Task OnShownAsync()
    {
        OnPropertyChanged(nameof(App));
        if (!Equals(_loadedFor, LoadKey()) || Mods == null)
            await LoadAsync(false);
        else
            Update();
    }

    public void Show(bool installed)
    {
        _showsInstalled = installed;
        Update();
    }

    private object LoadKey() => (App, App.Status, string.Join('\n', ModManager.Indexes)
#if !ANDROID
        , ADBManager.PrimaryDevice?.Serial
#endif
        );

    private async Task LoadAsync(bool refresh)
    {
        _loading?.Cancel();
        CancellationTokenSource loading = _loading = new();
        _loadedFor = null;
        object key = LoadKey();

        IsReady = false;
        Items = [];
        _sourceId = null;
        SetMessage("");

        if (App.Source is UnityApplicationFinder.Source.None or UnityApplicationFinder.Source.File)
            SetMessage("No game selected", "Pick a patched game in the Apps tab to manage its mods.", "Go to Apps", () => GoTo(nameof(Views.MainPage)));
        else if (!PermissionService.HaveRequired())
            SetMessage("Permissions are not set up yet", "LemonLoader needs storage access to manage mods.", "Go to Permissions", () => GoTo(nameof(Views.PermissionSetupPage)));
        else if (!App.IsPatched)
            SetMessage($"{App.AppName} isn't patched", "Mods need LemonLoader in the game first.", "Go to Patcher", () => GoTo(nameof(Views.PatchAppPage)));

        if (HasMessage)
        {
            _loadedFor = key;
            _loading = null;
            IsLoading = false;
            NotifyAll();
            return;
        }

        Subtitle = "Loading mods";
        IsLoading = true;
        NotifyAll();
        try
        {
            await ModManager.LoadAsync(App, refresh, loading.Token);
            _loadedFor = key;
        }
        catch (Exception) when (loading.IsCancellationRequested)
        {
            return; // a newer load took over
        }
        catch (Exception ex)
        {
            AppLog.Error($"Couldn't load the mods of {App.PackageName}", ex);
            SetMessage("Couldn't load mods", ex.Message, "Try again", () => LoadAsync(true));
            Subtitle = "";
        }
        _loading = null;
        IsLoading = false;
        Update();
    }

    private static Task GoTo(string page)
    {
        Shell.Current.GoToTabOnFirst(page);
        return Task.CompletedTask;
    }

    private async Task OpenSources()
    {
        if (Mods != null && IsReady)
            await Shell.Current.Navigation.PushAsync(new Views.ModSourcesPage());
    }

    private async Task ChooseSort()
    {
        int choice = await PopupHelper.Choose("Sort by", [.. _sorts.Select(s => s.Sort == _sort ? $"{s.Name} ✓" : s.Name)]);
        if (choice >= 0)
            SortBy(_sorts[choice].Sort);
    }

    private void SortBy(ModSort sort)
    {
        _sort = sort;
        Preferences.Default.Set(SortKey, _sort.ToString());
        Update();
    }

    private static async Task InstallFile()
    {
        // Android often doesn't know the type of a .dll, so anything can be picked there
        FileResult? file = await PatchAppPageViewModel.PickFile(new()
        {
            { DevicePlatform.Android, new[] { "*/*" } },
            { DevicePlatform.WinUI, new[] { ".zip", ".dll" } }
        });
        if (file != null && Mods is GameMods mods)
            await ModManager.InstallFileAsync(mods, file.FullPath);
    }

    private void Update()
    {
        if (Mods is not GameMods mods || _loadedFor == null || mods.App != App || !App.IsPatched)
        {
            NotifyAll();
            return;
        }

        IsReady = true;
        SetMessage("");
        IReadOnlyList<ModEntry> updates = mods.Updates;
        int installedCount = mods.Installed.Mods.Count + mods.ManualFiles.Count;
        HasUpdates = updates.Count > 0;
        UpdatesText = !HasUpdates ? "Have a mod as a file?" : updates.Count == 1 ? "1 update available" : $"{updates.Count} updates available";
        InstalledTab = installedCount > 0 ? $"Installed ({installedCount})" : "Installed";
        Subtitle = string.Join(" · ", new[]
        {
            mods.GameVersion == null ? null : ModItem.Version(mods.GameVersion),
            $"{installedCount} installed",
            HasUpdates ? (updates.Count == 1 ? "1 update" : $"{updates.Count} updates") : null,
        }.Where(s => s != null));

        string failed = string.Join(", ", mods.Sources.Where(s => s.State == ModSourceState.Failed).Select(s => s.Config.DisplayName));
        string failedIndexes = string.Join(", ", mods.Indexes.Where(i => i.Problem != null).Select(i => i.Name));
        Notice = mods.InstalledProblem != null ? mods.InstalledProblem
            : failedIndexes.Length > 0 ? $"Couldn't load the mod index {failedIndexes}. See Sources for why."
            : failed.Length > 0 ? $"Couldn't load {failed}. See Sources for why."
            : "";

        Chips = [.. mods.Sources.Select(s => s.Config).Prepend(null).Select(s => new SourceChip(
            s == null ? "All" : s.Type == ModSourceConfig.Thunderstore && s.Name == null ? "Thunderstore" : s.DisplayName,
            s?.Id == _sourceId,
            new Command(() => { _sourceId = s?.Id; Update(); })))];

        Items = _showsInstalled ? InstalledItems(mods) : BrowseItems(mods);
        if (Items.Count == 0 && Search.Length > 0 && !_showsInstalled)
            SetMessage("Nothing found", $"No mod matches \"{Search}\".");
        else if (Items.Count == 0 && _showsInstalled)
            SetMessage("No mods installed", "Mods you install, and .dll files you copy in yourself, show up here.");
        else if (Items.Count == 0)
            SetMessage(mods.Sources.Count > 0 || failedIndexes.Length > 0 ? "No mods to show" : "No mod sources for this game yet", "You can add a GitHub repository or Thunderstore community yourself.", "Add source", OpenSources);
        NotifyAll();
    }

    private List<ModItem> BrowseItems(GameMods mods)
    {
        string[] words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<ModEntry> found = ModCatalog.Sort(mods.Catalog.Mods, _sort)
            .Where(m => _sourceId == null || m.Source.Id == _sourceId)
            .Where(m => words.All(w => $"{m.Name} {m.Author} {m.Description}".Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            // A match in the name is more likely what was meant
            .OrderByDescending(m => words.Length > 0 && words.All(w => m.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .ToList();

        bool sections = words.Length == 0 && found.Count > 0 && found[0].Featured;
        ModEntry? firstOther = found.FirstOrDefault(m => !m.Featured);
        return found.Select(m => new ModItem(mods, m, mods.FindInstalled(m.Id))
        {
            Section = !sections ? null : m == found[0] ? "Featured" : m == firstOther ? "All mods" : null,
        }).ToList();
    }

    private static List<ModItem> InstalledItems(GameMods mods) =>
        mods.Installed.Mods.Select(m => new ModItem(mods, mods.Catalog.Find(m.Id), m, inInstalledList: true))
            .OrderByDescending(i => i.HasUpdate)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .Concat(mods.ManualFiles.Select(f => new ModItem(mods, null, null, f, inInstalledList: true)))
            .ToList();

    private void SetMessage(string title, string text = "", string button = "", Func<Task>? action = null) =>
        (MessageTitle, MessageText, MessageButton, _messageAction) = (title, text, button, action);

    // Everything changes together
    private void NotifyAll()
    {
        foreach (string property in new[]
        {
            nameof(App), nameof(IsReady), nameof(Subtitle), nameof(InstalledTab), nameof(ShowsBrowse), nameof(ShowsInstalled),
            nameof(BrowseColor), nameof(BrowseTextColor), nameof(InstalledColor), nameof(InstalledTextColor), nameof(Items), nameof(Chips), nameof(HasChips), nameof(SortText),
            nameof(UpdatesText), nameof(HasUpdates), nameof(Notice), nameof(HasNotice), nameof(MessageTitle), nameof(MessageText),
            nameof(MessageButton), nameof(HasMessage), nameof(HasMessageButton),
        })
            OnPropertyChanged(property);
    }

    public sealed record SourceChip(string Name, bool Selected, ICommand SelectCommand)
    {
        public Color Background => Color.FromArgb(Selected ? "#3b4538" : "#272e25");
        public Color TextColor => TabTextColor(Selected);
    }
}
