using MelonLoader.Installer.App.Views;
using MelonLoader.Installer.Core;
using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Windows.Input;

namespace MelonLoader.Installer.App.ViewModels;

public class MainPageViewModel : BindableObject
{
    public ObservableCollection<UnityApplicationFinder.Data> Items { get; } = [];

    public ICommand ItemTappedCommand { get; }
    public ICommand ModsTappedCommand { get; }
    public ICommand SelectAPKButtonCommand { get; }
    public ICommand RefreshCommand { get; }

    private bool _isLoading;
    private string _statusText = "";

    // Public setter: RefreshView writes to this when the user pulls to refresh.
    public bool IsLoading { get => _isLoading; set { if (_isLoading == value) return; _isLoading = value; OnPropertyChanged(); } }

    /// <summary>
    /// Shown under the header: loading, empty list hints, or nothing.
    /// </summary>
    public string StatusText { get => _statusText; private set { _statusText = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasStatusText)); } }
    public bool HasStatusText => !string.IsNullOrEmpty(StatusText);

    private CancellationTokenSource? _searchCancellation;

    public MainPageViewModel()
    {
        ItemTappedCommand = new Command<UnityApplicationFinder.Data>(async item => await OnItemTapped(item, nameof(PatchAppPage)));
        ModsTappedCommand = new Command<UnityApplicationFinder.Data>(async item => await OnItemTapped(item, nameof(ModsPage)));
        SelectAPKButtonCommand = new Command(async () => await OnTapSelectAPKButton());
        RefreshCommand = new Command(StartAppSearch);

        ADBManager.PrimaryDeviceChanged += () => MainThread.BeginInvokeOnMainThread(StartAppSearch);
        PatchCoordinator.SessionCompleted += _ => MainThread.BeginInvokeOnMainThread(StartAppSearch);
        PermissionService.PermissionsChanged += () => MainThread.BeginInvokeOnMainThread(() =>
        {
            // The app list itself doesn't need storage access, but a failed first load is worth retrying.
            if (Items.Count == 0 && !IsLoading)
                StartAppSearch();
        });

#if DEBUG
        DebugHooks.RefreshApps = () => MainThread.BeginInvokeOnMainThread(StartAppSearch);
#endif
        StartAppSearch();
    }

    /// <summary>
    /// Cancels any running search and starts a new one. Runs on a background task so the UI never waits on it.
    /// </summary>
    private void StartAppSearch()
    {
        _searchCancellation?.Cancel();
        CancellationTokenSource cancellation = _searchCancellation = new();
        CancellationToken token = cancellation.Token;

        Items.Clear();
        IsLoading = true;
        StatusText = "Apps are loading, please wait.";

#if !ANDROID
        if (!ADBManager.HasPrimaryDevice)
        {
            IsLoading = false;
            StatusText = "No device selected. Pick one in the ADB Devices tab, or patch an APK file with the button above.";
            return;
        }
#endif

        Task.Run(() =>
        {
            UnityApplicationFinder.Reset();
            foreach (var app in UnityApplicationFinder.Find(token))
            {
                if (token.IsCancellationRequested)
                    return;

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (!token.IsCancellationRequested)
                        Items.Add(app);
                });
            }
        }, token).ContinueWith(task =>
        {
            if (token.IsCancellationRequested)
                return;

            if (task.Exception != null)
                AppLog.Error("App search failed", task.Exception);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (token.IsCancellationRequested)
                    return;

                IsLoading = false;
                StatusText = task.Exception != null ? "Loading apps failed. Pull to refresh to try again."
                    : Items.Count == 0 ? "No compatible Unity apps found. Only 64-bit (ARM64) IL2CPP Unity games can be patched."
                    : "";
            });
        }, TaskScheduler.Default);
    }

    private static async Task OnTapSelectAPKButton()
    {
        FilePickerFileType apkType = new(new Dictionary<DevicePlatform, IEnumerable<string>>
        {
            { DevicePlatform.Android, new[] { "application/vnd.android.package-archive" } },
            { DevicePlatform.WinUI, new[] { ".apk" } }
        });

        FileResult? result;
        try
        {
            result = await FilePicker.Default.PickAsync(new PickOptions() { FileTypes = apkType });
        }
        catch (Exception ex)
        {
            AppLog.Error("APK file picker failed", ex);
            await PopupHelper.Toast("Couldn't open the file picker.");
            return;
        }

        if (result == null)
            return;

        string? problem = await Task.Run(() => CheckApk(result.FullPath));
        if (problem != null)
        {
            await PopupHelper.Toast(problem);
            return;
        }

        Plugin.ClearPlugins();

        UnityApplicationFinder.Data data = new(Path.GetFileNameWithoutExtension(result.FullPath), "", UnityApplicationFinder.Status.Unpatched, UnityApplicationFinder.Source.File, [result.FullPath], null);
        if (PatchAppPageViewModel.TrySelectApp(data))
            Shell.Current.GoToTabOnFirst(nameof(PatchAppPage));
    }

    /// <returns>Why the APK can't be patched, or null if it looks fine.</returns>
    private static string? CheckApk(string path)
    {
        try
        {
            using FileStream apkStream = File.OpenRead(path);
            using ZipArchive archive = new(apkStream, ZipArchiveMode.Read);

            if (!archive.Entries.Any(a => a.FullName.Contains("arm64-v8a")))
                return "Selected APK does not support ARM64 and cannot be patched.";
            if (archive.GetEntry("lib/arm64-v8a/libunity.so") == null)
                return "Selected APK is not a Unity app and cannot be patched.";
            if (archive.GetEntry("lib/arm64-v8a/libil2cpp.so") == null)
                return "Selected APK is not IL2CPP and cannot be patched.";

            return null;
        }
        catch (IOException ex)
        {
            AppLog.Error($"Failed to read selected APK {path}", ex);
            return "Failed to access the selected APK.";
        }
        catch (Exception ex)
        {
            AppLog.Error($"Selected APK {path} is invalid", ex);
            return "Selected APK is invalid or unsupported.";
        }
    }

    private static async Task OnItemTapped(UnityApplicationFinder.Data item, string page)
    {
        if (item.Status == UnityApplicationFinder.Status.Unsupported)
        {
            await PopupHelper.Toast("This app is unsupported.");
            return;
        }

        if (!PermissionService.HaveRequired())
        {
            await PopupHelper.Toast("Permissions are not set up yet.");
            Shell.Current.GoToTabOnFirst(nameof(PermissionSetupPage));
            return;
        }

        if (PatchAppPageViewModel.TrySelectApp(item))
            Shell.Current.GoToTabOnFirst(page);
    }
}
