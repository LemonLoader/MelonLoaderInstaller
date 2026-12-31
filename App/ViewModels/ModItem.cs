using MelonLoader.Installer.Core.Mods;
using System.Windows.Input;

namespace MelonLoader.Installer.App.ViewModels;

/// <summary>
/// A mod as shown in a list or on its page: from a source, installed, or both.
/// </summary>
public sealed class ModItem
{
    private static readonly string[] _tileColors = ["#74c0fc", "#b2f2bb", "#ffd8a8", "#e599f7", "#ffa8a8", "#63e6be", "#ffe066", "#91a7ff"];

    public GameMods Mods { get; }
    public ModEntry? Entry { get; }
    public InstalledMod? Installed { get; }

    /// <summary>Path of a file that was copied in by hand; there's no entry or record then.</summary>
    public string? ManualFile { get; }

    /// <summary>Heading above the item, for the first one of a section.</summary>
    public string? Section { get; init; }
    public bool HasSection => Section != null;

    public string Id { get; }
    public string Name { get; }
    public string Author { get; }
    public string? Icon { get; }
    public string Letter { get; }
    public Color TileColor { get; }

    public string Badge { get; }
    public Color BadgeColor { get; }
    public string Detail { get; }

    public bool HasUpdate { get; }
    public bool IsBlocked => Entry?.Blocker != null;
    public bool HasWarning => !IsBlocked && Entry?.Warnings.Any(w => w.Level == "warning") == true;
    public double Opacity => IsBlocked && Installed == null ? 0.5 : 1;

    public string ActionText { get; }
    public bool ShowsAction { get; }
    public bool ShowsInstalled { get; }
    public bool ShowsRemove { get; }

    public ICommand ActionCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand OpenCommand { get; }

    public ModItem(GameMods mods, ModEntry? entry, InstalledMod? installed, string? manualFile = null, bool inInstalledList = false)
    {
        Mods = mods;
        Entry = entry;
        Installed = installed;
        ManualFile = manualFile;

        Id = entry?.Id ?? installed?.Id ?? manualFile ?? "";
        Name = entry?.Name ?? installed?.Name ?? Path.GetFileName(manualFile) ?? "";
        Author = entry?.Author ?? installed?.Author ?? "";
        Icon = entry?.Icon;
        Letter = manualFile != null || Name.Length == 0 ? "?" : Name[..1].ToUpperInvariant();
        TileColor = Color.FromArgb(manualFile != null ? "#dee2e6" : _tileColors[Name.Sum(c => c) % _tileColors.Length]);

        (Badge, string badgeColor) = entry == null ? (manualFile != null ? "Manual" : "No source", "#969696")
            : ModManager.IsLocal(entry.Source) ? ("Local", "#e599f7")
            : entry.Source.Type == ModSourceConfig.Thunderstore ? ("Thunderstore", "#91a7ff")
            : ("GitHub", "#dbf4dd");
        BadgeColor = Color.FromArgb(badgeColor);

        HasUpdate = entry != null && installed != null && mods.Catalog.FindUpdate(installed) != null;
        Detail = manualFile != null ? $"{manualFile} · not from a source"
            : IsBlocked && installed == null ? entry!.Blocker!.Text
            : HasUpdate ? $"{Version(installed!.Version)} → {Version(entry!.Version)}"
            : inInstalledList ? $"{Version(installed!.Version)}{(entry == null ? "" : " · up to date")}"
            : $"{Author} · {Version(entry?.Version ?? installed!.Version)}{(string.IsNullOrWhiteSpace(entry?.Description) ? "" : $" · {entry.Description}")}";

        ActionText = HasUpdate ? "Update" : "Get";
        ShowsAction = entry != null && !IsBlocked && (installed == null || HasUpdate);
        ShowsInstalled = installed != null && !HasUpdate && !inInstalledList;
        ShowsRemove = inInstalledList && !HasUpdate;

        ActionCommand = new Command(async () => await ModManager.InstallAsync(mods, [entry!]));
        RemoveCommand = new Command(async () =>
        {
            if (manualFile != null)
                await ModManager.RemoveManualFileAsync(mods, manualFile);
            else
                await ModManager.RemoveAsync(mods, installed!);
        });
        OpenCommand = new Command(async () =>
        {
            if (manualFile == null)
                await Shell.Current.Navigation.PushAsync(new Views.ModDetailsPage(Id));
        });
    }

    public static string Version(string version) => version.StartsWith('v') ? version : "v" + version;
}
