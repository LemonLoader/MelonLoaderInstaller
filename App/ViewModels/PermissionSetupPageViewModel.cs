using MelonLoader.Installer.App.Views;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace MelonLoader.Installer.App.ViewModels;

public class PermissionSetupPageViewModel : BindableObject
{
    public ObservableCollection<RequiredPermission> Permissions { get; } = [];

    public ICommand ItemTappedCommand { get; }
    public ICommand ContinueTappedCommand { get; }

    public bool AllGranted => Permissions.All(p => p.IsGranted);

    public string Summary => AllGranted
        ? "Everything is set up. You're ready to patch."
        : "LemonLoader needs these before it can patch apps. Tap each one, allow it in the settings screen that opens, then come back.";

    public string ContinueText => AllGranted ? "Continue" : "Skip for Now";

    public PermissionSetupPageViewModel()
    {
        ItemTappedCommand = new Command<RequiredPermission>(async p => await OnItemTapped(p));
        ContinueTappedCommand = new Command(OnContinueTapped);

        foreach (PermissionKind kind in PermissionService.Required)
            Permissions.Add(new RequiredPermission(kind));

        PermissionService.PermissionsChanged += () => MainThread.BeginInvokeOnMainThread(Refresh);
        Refresh();
    }

    public void Refresh()
    {
        bool wasAllGranted = AllGranted;

        foreach (RequiredPermission permission in Permissions)
            permission.Refresh();

        OnPropertyChanged(nameof(AllGranted));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(ContinueText));

        if (!wasAllGranted && AllGranted && Permissions.Count > 0)
            AppLog.Info("All required permissions granted");

        if (PermissionService.NeedsRestartForObbAccess && !_restartOffered)
        {
            _restartOffered = true;
            _ = OfferRestart();
        }
    }

    private static bool _restartOffered;

    private static async Task OfferRestart()
    {
        bool restart = await PopupHelper.TwoAnswerQuestion(
            "LemonLoader needs to restart before it can back up games' OBB files (downloaded game data) while patching.",
            "Restart Required", "Restart Now", "Later");
        if (restart)
            PermissionService.RestartApp();
    }

    private static async Task OnItemTapped(RequiredPermission item)
    {
        if (item.IsGranted)
            return;

        await PermissionService.RequestAsync(item.Kind);
    }

    private void OnContinueTapped()
    {
        Shell.Current.GoToTabOnFirst(nameof(MainPage));
    }

    public class RequiredPermission(PermissionKind kind) : BindableObject
    {
        private bool _isGranted;

        public PermissionKind Kind { get; } = kind;

        public string Name => Kind switch
        {
            PermissionKind.AllFilesAccess => "All Files Access",
            PermissionKind.LegacyStorage => "Storage Access",
            PermissionKind.InstallPackages => "Install Unknown Apps",
            _ => Kind.ToString(),
        };

        public string Description => Kind switch
        {
            PermissionKind.AllFilesAccess or PermissionKind.LegacyStorage => "Lets LemonLoader read the game's files and save patched APKs, backups and logs in a folder you can open.",
            PermissionKind.InstallPackages => "Lets LemonLoader install the patched game (and restore the original).",
            _ => "",
        };

        public bool IsGranted
        {
            get => _isGranted;
            private set
            {
                if (_isGranted == value)
                    return;
                _isGranted = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ButtonText));
                OnPropertyChanged(nameof(ButtonBackgroundColor));
                OnPropertyChanged(nameof(ButtonTextColor));
            }
        }

        public string ButtonText => IsGranted ? "✓ Granted" : "Grant Permission";
        public Color ButtonBackgroundColor => (Color)Application.Current!.Resources[IsGranted ? "Dark" : "Light"];
        public Color ButtonTextColor => (Color)Application.Current!.Resources[IsGranted ? "ExtraLight" : "Primary"];

        public void Refresh() => IsGranted = PermissionService.IsGranted(Kind);
    }
}
