using System.Collections.Generic;
using System.Linq;

namespace MelonLoader.Installer.Core;

/// <summary>
/// A group of manifest entries a patch can add to the game, shown to users as one choice.
/// </summary>
/// <param name="Id">Stable identifier, used in options and logs.</param>
/// <param name="Permissions">uses-permission names to add.</param>
/// <param name="Features">uses-feature names to add, as not required (so devices without them can still install).</param>
/// <param name="Runtime">Whether Android also asks the user at runtime, which the game or a mod has to trigger.</param>
public sealed record GamePermission(string Id, string Name, string Description, string[] Permissions, string[]? Features = null,
    bool DefaultEnabled = false, bool Runtime = false);

/// <summary>
/// Permissions the patcher can add to a game. Storage and internet are always added since MelonLoader needs them; the rest
/// are for mods, and only what was chosen gets added. Permissions the game already declares are left alone.
/// </summary>
public static class GamePermissions
{
    /// <summary>
    /// Always added: MelonLoader keeps its files and logs in shared storage, and downloads what assembly generation needs.
    /// </summary>
    public static readonly string[] Required =
    [
        "android.permission.READ_EXTERNAL_STORAGE",
        "android.permission.WRITE_EXTERNAL_STORAGE",
        "android.permission.MANAGE_EXTERNAL_STORAGE",
        "android.permission.INTERNET",
        "android.permission.ACCESS_NETWORK_STATE",
    ];

    public static readonly IReadOnlyList<GamePermission> Optional =
    [
        new("microphone", "Microphone", "Voice chat in multiplayer mods.",
            ["android.permission.RECORD_AUDIO"], DefaultEnabled: true, Runtime: true),
        new("local_network", "Local network discovery", "Finding games hosted on the same Wi-Fi (LAN multiplayer).",
            ["android.permission.ACCESS_WIFI_STATE", "android.permission.CHANGE_WIFI_MULTICAST_STATE"]),
        new("vibration", "Vibration", "Controller or phone vibration from mods.",
            ["android.permission.VIBRATE"]),
        new("bluetooth", "Bluetooth", "Bluetooth devices such as controllers or haptic vests.",
            ["android.permission.BLUETOOTH", "android.permission.BLUETOOTH_ADMIN", "android.permission.BLUETOOTH_CONNECT", "android.permission.BLUETOOTH_SCAN"],
            Runtime: true),
        new("camera", "Camera", "Mods that use the camera.",
            ["android.permission.CAMERA"], ["android.hardware.camera"], Runtime: true),
        new("hand_tracking", "Quest hand tracking", "Hand tracking on Meta Quest, for mods that add it to games without it.",
            ["com.oculus.permission.HAND_TRACKING"], ["oculus.software.handtracking"]),
        new("eye_face_tracking", "Quest eye & face tracking", "Eye and face tracking on Quest Pro and similar headsets.",
            ["com.oculus.permission.EYE_TRACKING", "com.oculus.permission.FACE_TRACKING"], ["oculus.software.eye_tracking", "oculus.software.face_tracking"],
            Runtime: true),
    ];

    public static IReadOnlySet<string> DefaultIds { get; } = Optional.Where(p => p.DefaultEnabled).Select(p => p.Id).ToHashSet();

    public static GamePermission? Find(string id) => Optional.FirstOrDefault(p => p.Id == id);
}
