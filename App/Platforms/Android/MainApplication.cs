using Android.App;
using Android.Runtime;

namespace MelonLoader.Installer.App;

[Application]
public class MainApplication : MauiApplication
{
	public MainApplication(IntPtr handle, JniHandleOwnership ownership)
		: base(handle, ownership)
	{
	}

	public override void OnCreate()
	{
		MelonLoader.Installer.App.Services.PermissionService.CaptureStartupState();
		base.OnCreate();
	}

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
