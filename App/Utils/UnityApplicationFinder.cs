using System.Collections.Concurrent;
using System.Reflection;

#if ANDROID
using Android.Content.PM;
using Android.Graphics.Drawables;
#endif

namespace MelonLoader.Installer.App.Utils
{
    public static class UnityApplicationFinder
    {
        private static readonly ConcurrentDictionary<string, Data> _cachedDatas = new();

        public static void Reset() => _cachedDatas.Clear();

        /// <summary>
        /// Apps found by the last search.
        /// </summary>
        public static IReadOnlyCollection<Data> All => _cachedDatas.Values.ToArray();

        public static IEnumerable<Data> Find(CancellationToken token = default)
        {
#if ANDROID
            PackageManager pm = Platform.CurrentActivity!.PackageManager ?? throw new Exception("PackageManager is null, how does this happen?");
            IList<ApplicationInfo> allPackages = pm.GetInstalledApplications(PackageInfoFlags.MetaData);

            foreach (ApplicationInfo package in allPackages)
            {
                if (token.IsCancellationRequested)
                    yield break;

                if (package.NativeLibraryDir == null)
                    continue;

                string[]? libs = null;

                try
                {
                    libs = Directory.GetFiles(package.NativeLibraryDir);
                    bool isUnity = libs.Any(f => f.Contains("libunity.so")) && libs.Any(f => f.Contains("libil2cpp.so"));
                    bool hasPlayer = pm.GetLaunchIntentForPackage(package.PackageName!)?.Component?.ClassName?.Contains("UnityPlayer") ?? false;
                    if (!isUnity && !hasPlayer)
                        continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // This probably means that it's a special app that we can't access
                    continue;
                }

                string name = pm.GetApplicationLabel(package);

                Status status = GetStatusFromInfo(package, libs);

                byte[]? iconData = null;
                Drawable? iconDrawable = package.LoadIcon(pm);
                if (iconDrawable != null)
                {
                    // Anything but a bitmap can be drawn larger than its own size, which is small on low-density devices
                    int minimum = iconDrawable is BitmapDrawable ? 1 : 192;
                    int width = Math.Max(iconDrawable.IntrinsicWidth, minimum);
                    int height = Math.Max(iconDrawable.IntrinsicHeight, minimum);

                    Android.Graphics.Bitmap bitmap = Android.Graphics.Bitmap.CreateBitmap(width, height, Android.Graphics.Bitmap.Config.Argb8888!);

                    if (iconDrawable is BitmapDrawable bitmapDrawable)
                    {
                        bitmapDrawable.SetAntiAlias(true);
                    }

                    iconDrawable.SetBounds(0, 0, width, height);

                    Android.Graphics.Canvas canvas = new(bitmap);
                    iconDrawable.Draw(canvas);

                    using MemoryStream ms = new();
                    bitmap.Compress(Android.Graphics.Bitmap.CompressFormat.Png!, 100, ms);
                    iconData = ms.ToArray();

                    bitmap.Recycle();
                }

                List<string> apks = [ package.PublicSourceDir! ];
                if (package.SplitPublicSourceDirs != null)
                    apks.AddRange(package.SplitPublicSourceDirs);

                Data data = new(name, package.PackageName!, status, Source.PackageManager, [.. apks], iconData);
                _cachedDatas[package.PackageName!] = data;
                yield return data;
            }
#else
            List<Data> datas;
            try
            {
                datas = ADBManager.GetAppDatasFromListingTool();
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to list apps over ADB", ex);
                datas = [];
            }

            foreach (Data data in datas)
            {
                _cachedDatas[data.PackageName] = data;
                yield return data;
            }
#endif
        }

        public static Data? FromPackageName(string packageName)
        {
            if (_cachedDatas.TryGetValue(packageName, out Data? data) && data != null)
                return data;

            return null;
        }

#if ANDROID
        private static Status GetStatusFromInfo(ApplicationInfo info, string[]? libs = null)
        {
            if (info.PackageName!.IsBad())
                return Status.Unsupported;

            libs ??= Directory.GetFiles(info.NativeLibraryDir!);

            Status status = Status.Unpatched;
            if (!info.NativeLibraryDir?.Contains("arm64") ?? true)
                status = Status.Unsupported;
            if ((libs.Any(f => f.Contains("libBootstrap.so")) && libs.Any(f => f.Contains("libdobby.so"))) || HasPatchMarker(info.PublicSourceDir))
                status = Status.Patched;

            return status;
        }

        // Every patch adds this; 0.7.5+ no longer ships libBootstrap/libdobby
        private static bool HasPatchMarker(string? apkPath)
        {
            if (string.IsNullOrEmpty(apkPath))
                return false;
            try
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(apkPath);
                return (zip.GetEntry("assets/lemon_patch_date.txt") ?? zip.GetEntry("assets/melon_patch_date.txt")) != null;
            }
            catch (Exception)
            {
                return false;
            }
        }
#endif
        public class Data
        {
            public byte[] RawIconData { get; private set; }
            public string AppName { get; private set; }
            public string PackageName { get; private set; }
            public Status Status { get; internal set; }
            public Source Source { get; private set; }
            public string[] APKPaths { get; private set; }

            public bool IsPatched => Status == Status.Patched;
            public string StatusString => Status == Status.Unpatched ? "" : " • " + Status.ToString().ToUpper();

            public bool HasBackup
            {
                get
                {
                    string? backupDir = GetBackupDirectory();
                    return backupDir != null && Directory.Exists(backupDir) && Directory.GetFiles(backupDir, "*.apk").Length > 0;
                }
            }

            private static byte[] PlaceholderIcon
            {
                get
                {
                    if (_placeholderIcon == null)
                    {
                        using var stream = Assembly.GetCallingAssembly().GetManifestResourceStream("MelonLoader.Installer.App.Resources.Images.placeholder_icon.png");
                        using MemoryStream memStr = new();

                        stream!.CopyTo(memStr);

                        _placeholderIcon = memStr.ToArray();
                    }

                    return _placeholderIcon;
                }
            }
            private static byte[]? _placeholderIcon;

            public Data(string appName, string packageName, Status status, Source source, string[] apkPaths, byte[]? icon = null)
            {
                AppName = appName;
                PackageName = packageName;
                Status = status;
                Source = source;
                APKPaths = apkPaths;
                RawIconData = icon ?? PlaceholderIcon;
            }

            public string? GetBackupDirectory()
            {
                if (Source == Source.None || string.IsNullOrEmpty(PackageName))
                    return null;

                return AppPaths.BackupDirectoryFor(PackageName);
            }
        }

        public enum Status
        {
            Unpatched,
            Patched,
            Unsupported,
        }

        public enum Source
        {
            None,
            PackageManager,
            File,
            ADB
        }
    }
}