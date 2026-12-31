using AdvancedSharpAdbClient.Models;
using MelonLoader.Installer.App.Views;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace MelonLoader.Installer.App.ViewModels;

public class SelectADBDevicePageViewModel : BindableObject
{
    public ObservableCollection<DeviceData> Devices { get; } = [];

    public ICommand DeviceTappedCommand { get; }
    public ICommand RefreshButtonCommand { get; }
    public ICommand ContinueTappedCommand { get; }

    private string _statusText = "";
    public string StatusText { get => _statusText; private set { _statusText = value; OnPropertyChanged(); } }

    public SelectADBDevicePageViewModel()
    {
        DeviceTappedCommand = new Command<DeviceData>(async d => await OnDeviceTapped(d));
        RefreshButtonCommand = new Command(async () => await RefreshDevices());
        ContinueTappedCommand = new Command(GoBackToMain);
    }

    private static async Task OnDeviceTapped(DeviceData item)
    {
        if (item.State is DeviceState.NoPermissions or DeviceState.Unknown or DeviceState.Offline or DeviceState.Unauthorized)
        {
            await PopupHelper.Toast($"Selected device is {item.State}. Make sure you allowed USB debugging on the device.");
            return;
        }

        if (!await Task.Run(() => ADBManager.IsArm64(item)))
        {
            await PopupHelper.Toast("Selected device does not support ARM64, which is required for the loader to function.");
            return;
        }

        ADBManager.SetPrimaryDevice(item);
        Shell.Current.GoToTabOnFirst(nameof(MainPage));
    }

    public async Task RefreshDevices()
    {
        StatusText = "Looking for devices...";
        List<DeviceData> devices = await Task.Run(() => ADBManager.GetDevices().ToList());

        Devices.Clear();
        foreach (var device in devices)
            Devices.Add(device);

        StatusText = devices.Count == 0
            ? "No devices found. Connect your device with USB debugging enabled, then refresh."
            : "";
    }

    private void GoBackToMain()
    {
        Shell.Current.GoToTabOnFirst(nameof(MainPage));
    }
}
