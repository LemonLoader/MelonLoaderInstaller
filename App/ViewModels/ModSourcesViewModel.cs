using MelonLoader.Installer.Core.Mods;
using System.Windows.Input;

namespace MelonLoader.Installer.App.ViewModels;

public class ModSourcesViewModel : BindableObject
{
    private bool _isGitHub = true;
    private bool _isBusy;
    private bool _isAddingIndex;

    public IReadOnlyList<SourceItem> Sources { get; private set; } = [];
    public string Subtitle { get; private set; } = "";
    public IReadOnlyList<IndexItem> Indexes { get; private set; } = [];
    public string AddIndexText => _isAddingIndex ? "Checking..." : "Add index";

    public bool IsGitHub { get => _isGitHub; private set { _isGitHub = value; foreach (string p in new[] { nameof(IsGitHub), nameof(IsThunderstore), nameof(GitHubColor), nameof(GitHubTextColor), nameof(ThunderstoreColor), nameof(ThunderstoreTextColor) }) OnPropertyChanged(p); } }
    public bool IsThunderstore => !IsGitHub;
    public Color GitHubColor => ModsPageViewModel.TabColor(IsGitHub);
    public Color GitHubTextColor => ModsPageViewModel.TabTextColor(IsGitHub);
    public Color ThunderstoreColor => ModsPageViewModel.TabColor(!IsGitHub);
    public Color ThunderstoreTextColor => ModsPageViewModel.TabTextColor(!IsGitHub);

    public string Repo { get; set; } = "";
    public string Asset { get; set; } = "";
    public bool Prerelease { get; set; }
    public string Community { get; set; } = "";
    public bool IsBusy { get => _isBusy; private set { _isBusy = value; OnPropertyChanged(); OnPropertyChanged(nameof(AddText)); } }
    public string AddText => IsBusy ? "Checking..." : "Add";

    public ICommand BackCommand { get; }
    public ICommand GitHubCommand { get; }
    public ICommand ThunderstoreCommand { get; }
    public ICommand AddCommand { get; }
    public ICommand AddIndexCommand { get; }

    public ModSourcesViewModel()
    {
        BackCommand = new Command(async () => await Shell.Current.Navigation.PopAsync());
        GitHubCommand = new Command(() => IsGitHub = true);
        ThunderstoreCommand = new Command(() => IsGitHub = false);
        AddCommand = new Command(async () => await Add());
        AddIndexCommand = new Command(async () => await AddIndex());
        Update();
    }

    private async Task Add()
    {
        if (IsBusy || ModManager.Current is not GameMods mods)
            return;

        ModSourceConfig source;
        if (IsGitHub)
        {
            if (GitHubSource.ParseRepo(Repo) is not string repo)
            {
                await PopupHelper.Alert("Enter a repository as owner/repo or its GitHub address.", "Add source");
                return;
            }
            source = new() { Type = ModSourceConfig.GitHub, Repo = repo, Asset = string.IsNullOrWhiteSpace(Asset) ? null : Asset.Trim(), Prerelease = Prerelease };
        }
        else
        {
            // Also take an address like https://thunderstore.io/c/bonelab/
            string[] parts = (Community ?? "").Trim().Trim('/').Split('/');
            int index = Array.IndexOf(parts, "c");
            string community = (index >= 0 && index + 1 < parts.Length ? parts[index + 1] : parts[^1]).ToLowerInvariant();
            if (community.Length == 0 || !community.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                await PopupHelper.Alert("Enter the community's name from its address, e.g. bonelab from thunderstore.io/c/bonelab.", "Add source");
                return;
            }
            source = new() { Type = ModSourceConfig.Thunderstore, Community = community };
        }

        IsBusy = true;
        try
        {
            string? problem = await ModManager.AddUserSourceAsync(mods, source);
            if (problem != null)
            {
                await PopupHelper.Alert(problem, "Couldn't add the source");
                return;
            }
            Repo = Asset = Community = "";
            Prerelease = false;
            foreach (string property in new[] { nameof(Repo), nameof(Asset), nameof(Community), nameof(Prerelease) })
                OnPropertyChanged(property);
            await Reload(mods);
        }
        catch (Exception ex)
        {
            AppLog.Error("Couldn't add a mod source", ex);
            await PopupHelper.Alert(ex.Message, "Couldn't add the source");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task Remove(GameMods mods, ModSourceConfig source)
    {
        if (!await PopupHelper.TwoAnswerQuestion($"Remove {source.DisplayName}? Mods installed from it stay, but won't get updates.", "Remove source", "Remove", "Cancel"))
            return;
        ModManager.RemoveUserSource(mods, source);
        await Reload(mods);
    }

    private async Task AddIndex()
    {
        if (_isAddingIndex)
            return;
        string? location = await PopupHelper.Ask("Its address, or a folder with one. It can add sources to any game, so only add indexes you trust.", "Add a mod index");
        if (string.IsNullOrWhiteSpace(location) || ModManager.Current is not GameMods mods)
            return;

        _isAddingIndex = true;
        OnPropertyChanged(nameof(AddIndexText));
        try
        {
            if (await ModManager.AddIndexAsync(location) is string problem)
                await PopupHelper.Alert(problem, "Couldn't add the index");
            else
                await Reload(mods);
        }
        finally
        {
            _isAddingIndex = false;
            OnPropertyChanged(nameof(AddIndexText));
        }
    }

    private async Task ChangeIndex(GameMods mods, IndexItem item)
    {
        if (item.IsDefault)
            ModManager.UsesDefaultIndex = !item.IsOn;
        else if (await PopupHelper.TwoAnswerQuestion($"Remove {item.Name}? Mods installed from its sources stay, but won't get updates.", "Remove index", "Remove", "Cancel"))
            ModManager.RemoveIndex(item.Location);
        else
            return;
        await Reload(mods);
    }

    private async Task Reload(GameMods mods)
    {
        try
        {
            await ModManager.LoadAsync(mods.App, false, CancellationToken.None);
        }
        catch (Exception ex)
        {
            AppLog.Error("Couldn't reload mods", ex);
            await PopupHelper.Alert(ex.Message, "Couldn't reload mods");
        }
        Update();
    }

    private void Update()
    {
        if (ModManager.Current is not GameMods mods)
            return;
        Subtitle = $"Where mods for {mods.App.AppName} come from.";
        Sources = mods.Sources.Select(s => new SourceItem(s, new Command(async () => await Remove(mods, s.Config)))).ToList();
        IEnumerable<ModIndexResult> indexes = mods.Indexes;
        if (!ModManager.UsesDefaultIndex)
            indexes = indexes.Prepend(new(ModIndexClient.DefaultLocation, null, null));
        Indexes = indexes.Select(i => new IndexItem(i, !i.IsDefault || ModManager.UsesDefaultIndex, item => ChangeIndex(mods, item))).ToList();
        OnPropertyChanged(nameof(Indexes));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(Sources));
    }

    public sealed class IndexItem
    {
        private readonly ModIndexResult _index;

        public string Location => _index.Location;
        public string Name => _index.Name;
        public bool IsDefault => _index.IsDefault;
        public bool IsAdded => !IsDefault;
        public bool IsOn { get; }
        public string SwitchText => IsOn ? "Turn off" : "Turn on";
        public ICommand ChangeCommand { get; }

        public string Detail => !IsOn ? "Off"
            : _index.Problem ?? (_index.Game == null ? "Doesn't have this game"
            : _index.Game.Sources.Count == 1 ? "1 source for this game" : $"{_index.Game.Sources.Count} sources for this game");
        public Color StateColor => Color.FromArgb(!IsOn ? "#5b6658" : _index.Problem != null ? "#ff7b72" : "#69db7c");

        public IndexItem(ModIndexResult index, bool isOn, Func<IndexItem, Task> change)
        {
            _index = index;
            IsOn = isOn;
            ChangeCommand = new Command(async () => await change(this));
        }
    }

    public sealed record SourceItem(ModSourceResult Source, ICommand RemoveCommand)
    {
        public string Name => Source.Config.DisplayName;
        public bool IsLocal => ModManager.IsLocal(Source.Config);
        public Color StateColor => Color.FromArgb(Source.State switch { ModSourceState.Ok => "#69db7c", ModSourceState.Outdated => "#ffa94d", _ => "#ff7b72" });

        public string Detail
        {
            get
            {
                int count = Source.Contents.Mods.Count(m => !m.Unlisted);
                string mods = count == 1 ? "1 mod" : $"{count} mods";
                return Source.State switch
                {
                    ModSourceState.Ok => $"{mods} · updated {Age(Source.Contents.Fetched)}",
                    ModSourceState.Outdated => $"{mods} from {Age(Source.Contents.Fetched)}. {Source.Problem}",
                    _ => Source.Problem ?? "Failed",
                };
            }
        }

        public ICommand SuggestCommand { get; } = new Command(async () =>
        {
            ModSourceConfig config = Source.Config;
            string game = ModManager.Current?.App.AppName ?? "", package = ModManager.Current?.App.PackageName ?? "";
            string body = $"Game: {game} (`{package}`)\nSource: {config.Type}, {config.Repo ?? config.Community}{(config.Asset == null ? "" : $"\nAsset: `{config.Asset}`")}";
            await Launcher.Default.OpenAsync($"https://github.com/LemonLoader/ModIndex/issues/new?title={Uri.EscapeDataString($"Add {config.Repo ?? config.Community} to {game}")}&body={Uri.EscapeDataString(body)}");
        });

        private static string Age(DateTimeOffset time)
        {
            TimeSpan age = DateTimeOffset.UtcNow - time;
            return age.TotalMinutes < 2 ? "just now" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago" : age.TotalDays < 2 ? $"{(int)age.TotalHours} h ago" : $"{(int)age.TotalDays} days ago";
        }
    }
}
