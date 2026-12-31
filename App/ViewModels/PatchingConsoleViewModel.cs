using MelonLoader.Installer.Core;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace MelonLoader.Installer.App.ViewModels;

public class PatchingConsoleViewModel : BindableObject
{
    private readonly List<LogEntry> _allEntries = [];
    private SessionLogger? _logger;

    private string _title;
    private string _phase = "Starting";
    private bool _isRunning = true;
    private bool _showDetails;
    private Color _titleColor = Color.FromArgb("#fff9bf");

    /// <summary>
    /// Lines shown in the console. Debug lines only appear when <see cref="ShowDetails"/> is on; the log file always has them.
    /// </summary>
    public ObservableCollection<LogEntry> Entries { get; } = [];

    public string Title { get => _title; private set { _title = value; OnPropertyChanged(); } }
    public string Phase { get => _phase; private set { _phase = value; OnPropertyChanged(); } }
    public Color TitleColor { get => _titleColor; private set { _titleColor = value; OnPropertyChanged(); } }

    public bool IsRunning
    {
        get => _isRunning;
        private set { _isRunning = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsFinished)); }
    }

    public bool IsFinished => !IsRunning;

    public bool ShowDetails
    {
        get => _showDetails;
        set
        {
            if (_showDetails == value)
                return;
            _showDetails = value;
            OnPropertyChanged();
            RebuildVisibleEntries();
        }
    }

    public string? LogPath => _logger?.LogPath;

    public ICommand CopyLogCommand { get; }
    public ICommand ShareLogCommand { get; }
    public ICommand GoBackCommand { get; }
    public ICommand GetModsCommand { get; }

    private bool _offersMods;

    /// <summary>Whether to show "Get mods", after a game was patched.</summary>
    public bool OffersMods { get => _offersMods; private set { _offersMods = value; OnPropertyChanged(); } }

    public PatchingConsoleViewModel(string title)
    {
        _title = title + "...";
        CopyLogCommand = new Command(async () => await CopyLog());
        ShareLogCommand = new Command(async () => await ShareLog());
        GoBackCommand = new Command(async () => await GoBack(), () => IsFinished);
        GetModsCommand = new Command(async () =>
        {
            await GoBack();
            Shell.Current.GoToTabOnFirst(nameof(Views.ModsPage));
        });
    }

    public void Attach(SessionLogger logger)
    {
        _logger = logger;
        OnPropertyChanged(nameof(LogPath));
        logger.EntryLogged += entry => MainThread.BeginInvokeOnMainThread(() => Add(entry));
    }

    public void SetPhase(string phase) => MainThread.BeginInvokeOnMainThread(() => Phase = phase);

    public void Complete(PatchOutcome outcome, bool offerMods = false)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsRunning = false;
            Title = outcome.Success ? "Done" : "Failed";
            Phase = outcome.Success ? outcome.Message : "Something went wrong. Share the log when asking for help.";
            TitleColor = outcome.Success ? Color.FromArgb("#9be58f") : Color.FromArgb("#ff7b72");
            OffersMods = offerMods;
            ((Command)GoBackCommand).ChangeCanExecute();
        });
    }

    private void Add(LogEntry entry)
    {
        _allEntries.Add(entry);
        if (IsVisible(entry))
            Entries.Add(entry);
    }

    private bool IsVisible(LogEntry entry) => ShowDetails || entry.Level != PatchLogLevel.Debug;

    private void RebuildVisibleEntries()
    {
        Entries.Clear();
        foreach (LogEntry entry in _allEntries.Where(IsVisible))
            Entries.Add(entry);
    }

    private async Task CopyLog()
    {
        string text = _logger?.GetFullText() ?? string.Join(Environment.NewLine, _allEntries);
        await Clipboard.Default.SetTextAsync(text);
        await PopupHelper.Toast("Log copied to the clipboard.", CommunityToolkit.Maui.Core.ToastDuration.Short, "Copied");
    }

    private async Task ShareLog()
    {
        if (_logger == null || !File.Exists(_logger.LogPath))
        {
            await PopupHelper.Toast("The log file isn't available, use Copy instead.");
            return;
        }

        try
        {
#if WINDOWS
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{_logger.LogPath}\"") { UseShellExecute = true });
#else
            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = "Share installer log",
                File = new ShareFile(_logger.LogPath, "text/plain"),
            });
#endif
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to share log", ex);
            await PopupHelper.Toast($"Couldn't share the log ({ex.Message}). It's saved at {_logger.LogPath}");
        }
    }

    private static async Task GoBack()
    {
        await Shell.Current.Navigation.PopAsync();
    }
}
