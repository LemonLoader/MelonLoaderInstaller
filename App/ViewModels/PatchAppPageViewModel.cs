using MelonLoader.Installer.Core;
using System.IO.Compression;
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

        _currentAppData = data;
        return true;
    }

    public ICommand PatchTappedCommand { get; }
    public ICommand CustomPatchCommand { get; }
    public ICommand PatchLocalTappedCommand { get; }
    public ICommand RestoreTappedCommand { get; }

    public PatchAppPageViewModel()
    {
        PatchTappedCommand = new Command(async () => await DoPatch());
        CustomPatchCommand = new Command(async () => await SelectCustomPatch());
        PatchLocalTappedCommand = new Command(async () => await SelectLocalDepsWithPatch());
        RestoreTappedCommand = new Command(async () => await RestoreUnpatchedAPK());
    }

    private static async Task<FileResult?> PickFile(Dictionary<DevicePlatform, IEnumerable<string>> types)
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

        bool loadResult = Plugin.LoadPlugin(result.FullPath, out bool added, AppLog.Logger);
        if (!loadResult)
        {
            await PopupHelper.Toast("Selected file is not a valid LemonLoader plugin.");
            return;
        }

        AppLog.Info($"{(added ? "Added" : "Removed")} plugin(s) from {result.FileName}. Loaded: {string.Join(", ", Plugin.Loaded.Select(p => p.Name))}");
        await PopupHelper.Toast((added ? "Added " : "Removed ") + "selected plugin.");
    }

    private static async Task SelectLocalDepsWithPatch()
    {
        FileResult? result = await PickFile(new()
        {
            { DevicePlatform.Android, new[] { "application/zip" } },
            { DevicePlatform.WinUI, new[] { ".zip" } }
        });

        if (result == null)
            return;

        string? problem = await Task.Run(() => CheckUnityDependencies(result.FullPath));
        if (problem != null)
        {
            await PopupHelper.Toast(problem);
            return;
        }

        await DoPatch(result.FullPath);
    }

    /// <returns>Why the zip can't be used, or null if it looks fine.</returns>
    private static string? CheckUnityDependencies(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            using ZipArchive archive = new(stream, ZipArchiveMode.Read);

            if (!archive.Entries.Any(a => a.FullName.Contains("arm64-v8a")))
                return "Selected zip does not contain ARM64 libraries and cannot be used.";

            if ((archive.GetEntry("Libs/arm64-v8a/libunity.so") ?? archive.GetEntry("arm64-v8a/libunity.so")) == null)
                return "Selected zip does not contain libunity.so and cannot be used.";

            return null;
        }
        catch (Exception ex)
        {
            AppLog.Error($"Unity dependencies zip {path} is invalid", ex);
            return "Selected zip is invalid.";
        }
    }

    private static async Task DoPatch(string? localDepsPath = null)
    {
        if (_currentAppData == null)
        {
            await PopupHelper.Toast("No app selected.", CommunityToolkit.Maui.Core.ToastDuration.Short);
            return;
        }

        await PatchCoordinator.PatchAsync(_currentAppData, localDepsPath);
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
