package com.melonloader.nativeapplisting;

import android.annotation.SuppressLint;
import android.app.Application;
import android.content.Intent;
import android.content.Context;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageManager;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Matrix;
import android.graphics.drawable.BitmapDrawable;
import android.graphics.drawable.Drawable;
import android.os.Build;
import android.os.Looper;
import android.util.Base64;
import org.lsposed.hiddenapibypass.HiddenApiBypass;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.Objects;

import com.melonloader.nativeapplisting.UnityApplicationData.Status;

public class Core {
    @SuppressLint("NewApi")
    public static void main(String[] args) {
        if (Looper.getMainLooper() == null) {
            Looper.prepareMainLooper();
        }

        String[] abis = Build.SUPPORTED_64_BIT_ABIS;
        if (Arrays.stream(abis).noneMatch(a -> Objects.equals(a, "arm64-v8a")))
        {
            System.out.println("DEVICE_NOT_SUPPORTED");
            return;
        }

        try {
            if (Build.VERSION.SDK_INT >= 28) {
                HiddenApiBypass.addHiddenApiExemptions("");
            }

            @SuppressLint("PrivateApi") Class<?> cls = Class.forName("android.app.ActivityThread");
            Object thread = HiddenApiBypass.invoke(cls, null, "systemMain");
            Application app = (Application) HiddenApiBypass.invoke(cls, thread, "getApplication");

            Context ctx = app.getApplicationContext();
            PackageManager pkg = ctx.getPackageManager();

            // PackageManager.MATCH_ANY_USER (hidden): also games only installed on other accounts
            List<ApplicationInfo> infos;
            try {
                infos = pkg.getInstalledApplications(PackageManager.GET_META_DATA | 0x00400000);
            }
            catch (SecurityException ex) {
                infos = pkg.getInstalledApplications(PackageManager.GET_META_DATA);
            }
            for (ApplicationInfo info : infos) {
                try {
                    UnityApplicationData unity = describe(pkg, info);
                    if (unity != null)
                        print(unity);
                }
                catch (Throwable ex) {
                    System.err.println("Skipping " + info.packageName + ": " + ex);
                }
            }
        }
        catch (Throwable ex) {
            ex.printStackTrace();
        }

        System.out.flush();
        System.exit(0);
    }

    private static UnityApplicationData describe(PackageManager pkg, ApplicationInfo info) {
        String[] libs = new String[0];
        if (info.nativeLibraryDir != null) {
            String[] listed = new File(info.nativeLibraryDir).list();
            if (listed != null)
                libs = listed;
        }

        boolean isUnity = Arrays.stream(libs).anyMatch(f -> f.contains("libunity.so") || f.contains("libil2cpp.so"));
        boolean hasPlayer = false;

        Intent intent = pkg.getLaunchIntentForPackage(info.packageName);
        if (intent != null && intent.getComponent() != null)
            hasPlayer = intent.getComponent().getClassName().contains("UnityPlayer");

        if (!isUnity && !hasPlayer)
            return null;

        Status status = Status.Unpatched;
        if (info.nativeLibraryDir == null || !info.nativeLibraryDir.contains("arm64"))
            status = Status.Unsupported;

        boolean hasBootstrap = Arrays.stream(libs).anyMatch(f -> f.contains("libBootstrap.so"));
        boolean hasDobby = Arrays.stream(libs).anyMatch(f -> f.contains("libdobby.so"));
        if ((hasBootstrap && hasDobby) || hasPatchMarker(info.publicSourceDir))
            status = Status.Patched;

        String label = info.packageName;
        try {
            CharSequence loaded = pkg.getApplicationLabel(info);
            if (loaded != null && loaded.length() > 0)
                label = loaded.toString();
        }
        catch (Throwable ignored) {}
        label = label.replace('\r', ' ').replace('\n', ' ');

        List<String> apkPaths = new ArrayList<>();
        if (info.splitPublicSourceDirs != null)
            apkPaths.addAll(Arrays.asList(info.splitPublicSourceDirs));
        apkPaths.add(info.publicSourceDir);

        String icon = "";
        try {
            icon = drawableToBase64(info.loadIcon(pkg));
        }
        catch (Throwable ex) {
            System.err.println("No icon for " + info.packageName + ": " + ex);
        }

        return new UnityApplicationData(label, info.packageName, apkPaths.toArray(new String[0]), status, icon);
    }

    // Every patch adds this; 0.7.5+ no longer ships libBootstrap/libdobby
    private static boolean hasPatchMarker(String apkPath) {
        if (apkPath == null)
            return false;
        try (java.util.zip.ZipFile zip = new java.util.zip.ZipFile(apkPath)) {
            return zip.getEntry("assets/lemon_patch_date.txt") != null || zip.getEntry("assets/melon_patch_date.txt") != null;
        }
        catch (Throwable ex) {
            return false;
        }
    }

    private static void print(UnityApplicationData unity) {
        StringBuilder sb = new StringBuilder();
        sb.append("-----------------------------------\n");
        sb.append(unity.AppName).append('\n');
        sb.append(unity.PackageName).append('\n');
        sb.append(unity.Status.toString()).append('\n');
        sb.append(unity.EncodedIcon).append('\n');
        for (String path : unity.ApkPaths)
            sb.append(path).append('\n');
        System.out.print(sb);
        System.out.flush();
    }

    // Shown at 60 units, which is up to 180 pixels on high-DPI screens
    private static final int ICON_SIZE = 192;

    public static String drawableToBase64(Drawable drawable) {
        if (drawable instanceof BitmapDrawable && ((BitmapDrawable) drawable).getBitmap() != null) {
            Bitmap bitmap = ((BitmapDrawable) drawable).getBitmap();
            return bitmapToBase64(scaleBitmap(bitmap, ICON_SIZE, ICON_SIZE));
        }

        Bitmap bitmap = convertToBitmap(drawable);
        return bitmapToBase64(scaleBitmap(bitmap, ICON_SIZE, ICON_SIZE));
    }

    private static Bitmap convertToBitmap(Drawable drawable) {
        // Not a bitmap, so it can be drawn larger than its own size
        int width = Math.max(drawable.getIntrinsicWidth(), ICON_SIZE);
        int height = Math.max(drawable.getIntrinsicHeight(), ICON_SIZE);
        Bitmap bitmap = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888);
        Canvas canvas = new Canvas(bitmap);
        drawable.setBounds(0, 0, canvas.getWidth(), canvas.getHeight());
        drawable.draw(canvas);
        return bitmap;
    }

    private static Bitmap scaleBitmap(Bitmap bitmap, int width, int height) {
        int originalWidth = bitmap.getWidth();
        int originalHeight = bitmap.getHeight();

        if (originalWidth <= width && originalHeight <= height) {
            return bitmap;
        }

        float scaleWidth = ((float) width) / originalWidth;
        float scaleHeight = ((float) height) / originalHeight;
        float scaleFactor = Math.min(scaleWidth, scaleHeight);

        Matrix matrix = new Matrix();
        matrix.postScale(scaleFactor, scaleFactor);

        return Bitmap.createBitmap(bitmap, 0, 0, originalWidth, originalHeight, matrix, true);
    }

    @SuppressLint("NewApi")
    private static String bitmapToBase64(Bitmap bitmap) {
        ByteArrayOutputStream byteArrayOutputStream = new ByteArrayOutputStream();
        bitmap.compress(Bitmap.CompressFormat.PNG, 100, byteArrayOutputStream);
        byte[] byteArray = byteArrayOutputStream.toByteArray();
        return Base64.encodeToString(byteArray, Base64.DEFAULT).trim().replace("\n", "").replace("\r", "");
    }
}
