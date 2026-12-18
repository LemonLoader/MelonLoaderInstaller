#if DEBUG
using Android.App;
using Android.Content;

namespace MelonLoader.Installer.App.Platforms.Android;

/// <summary>
/// Debug builds only: lets adb drive the installer. Exported so the shell user can reach it; never in release builds.
/// adb shell am broadcast -n com.lavagang.melonloader.installer/com.lavagang.melonloader.installer.DebugCommandReceiver --es cmd "state"
/// </summary>
[BroadcastReceiver(Exported = true, Name = "com.lavagang.melonloader.installer.DebugCommandReceiver")]
public class DebugCommandReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        string command = intent?.GetStringExtra("cmd") ?? "help";
        _ = DebugCommands.Run(command);
    }
}
#endif
