using MelonLoader.Installer.Core.Mods;
using System.Windows.Input;

namespace MelonLoader.Installer.App.ViewModels;

public class ModSourcesViewModel : BindableObject
{
    private bool _isGitHub = true;
    private bool _isBusy;

    public IReadOnlyList<SourceItem> Sources { get; private set; } = [];
    public string Subtitle { get; private set; } = "";
    public string IndexLocation => ModManager.IndexLocation;

    public bool IsGitHub { get => _isGitHub; private set { _isGitHub = value; foreach (string p in new[] { nameof(IsGitHub), nameof(IsThunderstore), nameof(GitHubColor), nameof(GitHubTextColor), nameof(ThunderstoreColor), nameof(ThunderstoreTextColor) }) OnPropertyChanged(p); } }
    public bool IsThunderstore => !IsGitHub;
    public Color GitHubColor => TabColor(IsGitHub);
    public Color GitHubTextColor => TabColor(!IsGitHub);
    public Color ThunderstoreColor => TabColor(!IsGitHub);
    public Color ThunderstoreTextColor => TabColor(IsGitHub);
    private static Color TabColor(bool selected) => Color.FromArgb(selected ? "#fff9bf" : "#161613");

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
    public ICommand ChangeIndexCommand { get; }

    public ModSourcesViewModel()
    {
        BackCommand = new Command(async () => await Shell.Current.Navigation.PopAsync());
        GitHubCommand = new Command(() => IsGitHub = true);
        ThunderstoreCommand = new Command(() => IsGitHub = false);
        AddCommand = new Command(async () => await Add());
        ChangeIndexCommand = new Command(async () => await ChangeIndex());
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

    private async Task ChangeIndex()
    {
        string? location = await PopupHelper.Ask("Address or folder of the mod index. Leave it empty for the default.", "Mod index", IndexLocation);
        if (location == null || ModManager.Current is not GameMods mods)
            return;
        ModManager.IndexLocation = location;
        OnPropertyChanged(nameof(IndexLocation));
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
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(Sources));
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
