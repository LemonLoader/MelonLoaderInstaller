using MelonLoader.Installer.Core.Mods;
using System.Windows.Input;

namespace MelonLoader.Installer.App.ViewModels;

public class ModDetailsViewModel : BindableObject
{
    private readonly string _id;

    public ModJob Job => ModManager.Job;
    public ModItem? Item { get; private set; }

    public string Byline { get; private set; } = "";
    public string Description { get; private set; } = "";
    public IReadOnlyList<Banner> Banners { get; private set; } = [];
    public IReadOnlyList<Need> Needs { get; private set; } = [];
    public bool HasNeeds => Needs.Count > 0;

    public string InstallText { get; private set; } = "";
    public bool CanInstall => InstallText.Length > 0;
    public bool CanReinstall => IsInstalled && !CanInstall && Item?.Entry is { Blocker: null };
    public bool IsInstalled => Item?.Installed != null;
    public string PageText { get; private set; } = "";
    public bool HasPage => PageText.Length > 0;

    public ICommand BackCommand { get; }
    public ICommand InstallCommand { get; }
    public ICommand OpenPageCommand { get; }

    public ModDetailsViewModel(string id)
    {
        _id = id;
        BackCommand = new Command(async () => await Shell.Current.Navigation.PopAsync());
        InstallCommand = new Command(async () => await ModManager.InstallAsync(Item!.Mods, [Item.Entry!]));
        OpenPageCommand = new Command(async () =>
        {
            if (Uri.TryCreate(Item?.Entry?.Listing.Page, UriKind.Absolute, out Uri? page) && page.Scheme == Uri.UriSchemeHttps)
                await Launcher.Default.OpenAsync(page);
        });
        Update();
    }

    public void Attach() { ModManager.Changed += Update; Update(); }
    public void Detach() => ModManager.Changed -= Update;

    private void Update()
    {
        if (ModManager.Current is not GameMods mods)
            return;

        ModEntry? entry = mods.Catalog.Find(_id);
        // The entry can be a replacement for the installed mod
        InstalledMod? installed = mods.FindInstalled(_id) ?? (entry == null ? null : mods.FindInstalled(entry.Id));
        if (entry == null && installed == null)
        {
            // Removed, and no source has it anymore. Keep showing what it was, without actions
            if (Item != null)
                Item = new ModItem(mods, null, Item.Installed);
            InstallText = "";
            NotifyAll();
            return;
        }

        ModItem item = Item = new ModItem(mods, entry, installed);
        Byline = string.Join(" · ", new[] { item.Author, ModItem.Version(entry?.Version ?? installed!.Version), entry?.Listing.Size > 0 ? Size(entry.Listing.Size) : null, entry?.Listing.Updated?.LocalDateTime.ToString("d") }.Where(s => !string.IsNullOrEmpty(s)));
        Description = entry?.Description ?? (entry == null ? "None of this game's sources has this mod anymore, so it can't be updated." : "");
        Banners = entry?.Warnings.Select(w => new Banner(w)).ToList() ?? [];
        PageText = entry?.Listing.Page == null ? "" : entry.Source.Type == ModSourceConfig.Thunderstore ? "View on Thunderstore" : "View on GitHub";

        ModInstallPlan plan = entry == null ? new([], []) : mods.Catalog.Plan([entry], mods.Installed);
        Needs = (entry?.Dependencies ?? []).Select(id =>
        {
            ModEntry? need = mods.Catalog.Find(id);
            string state = need == null ? "not found in any source"
                : plan.Mods.Contains(need) ? (mods.FindInstalled(need.Id) == null ? ModItem.Version(need.Version) : $"updates to {ModItem.Version(need.Version)}")
                : "already installed";
            return new Need(need?.Name ?? id[(id.IndexOf(':') + 1)..], state);
        }).ToList();
        // What the dependencies need in turn
        Needs = [.. Needs, .. plan.Mods.Where(m => m != entry && !entry!.Dependencies.Any(d => mods.Catalog.Find(d) == m)).Select(m => new Need(m.Name, ModItem.Version(m.Version)))];

        InstallText = entry == null || item.IsBlocked || installed != null && !item.HasUpdate ? ""
            : item.HasUpdate ? $"Update to {ModItem.Version(entry.Version)}"
            : plan.Mods.Count > 1 ? $"Install {plan.Mods.Count} mods" : "Install";
        NotifyAll();
    }

    private static string Size(long bytes) => bytes < 1024 * 1024 ? $"{Math.Max(1, bytes / 1024)} KB" : $"{bytes / 1024.0 / 1024.0:0.#} MB";

    private void NotifyAll()
    {
        foreach (string property in new[] { nameof(Item), nameof(Byline), nameof(Description), nameof(Banners), nameof(Needs), nameof(HasNeeds), nameof(InstallText), nameof(CanInstall), nameof(CanReinstall), nameof(IsInstalled), nameof(PageText), nameof(HasPage) })
            OnPropertyChanged(property);
    }

    public sealed record Need(string Name, string State);

    public sealed record Banner(ModWarning Warning)
    {
        public string Text => Warning.Text;
        public Color TextColor => Color.FromArgb(Warning.Level switch { "block" => "#ffa8a8", "info" => "#dbf4dd", _ => "#ffc078" });
        public Color Background => Color.FromArgb(Warning.Level switch { "block" => "#3a2322", "info" => "#272e25", _ => "#372a1c" });
        public Color Stroke => Color.FromArgb(Warning.Level switch { "block" => "#804040", "info" => "#4a5647", _ => "#7f5a30" });
    }
}
