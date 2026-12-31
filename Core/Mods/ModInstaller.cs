using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core.Mods;

/// <param name="Mod">Name of the mod being worked on.</param>
/// <param name="Index">Its number, from 1.</param>
/// <param name="Fraction">How much of it is done, 0 to 1.</param>
public sealed record ModProgress(string Mod, int Index, int Count, string Action, double Fraction);

/// <summary>
/// Installs, updates and removes a game's mods, and keeps track of which files belong to which mod.
/// </summary>
/// <param name="tempDirectory">For downloads. Emptied after each mod.</param>
public sealed class ModInstaller(IModStorage storage, HttpClient client, string tempDirectory, IPatchLogger logger)
{
    public const string RecordPath = "ModManager/installed.json";

    /// <exception cref="InvalidDataException">The record is damaged or from a newer installer.</exception>
    public static async Task<InstalledMods> GetInstalledAsync(IModStorage storage, CancellationToken cancellationToken = default)
    {
        string? text = await storage.ReadTextAsync(RecordPath, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text))
            return new();

        InstalledMods? mods;
        try
        {
            mods = JsonSerializer.Deserialize(text, ModJson.Default.InstalledMods);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The list of installed mods ({RecordPath}) is damaged. Delete it to start over; the mods themselves stay.", ex);
        }

        if (mods == null || mods.Format > 1)
            throw new InvalidDataException("The game's mods were managed by a newer version of the installer. Update this one to change them.");
        return mods;
    }

    /// <summary>
    /// .dll files in Mods and Plugins that no installed mod owns, i.e. ones copied there by hand.
    /// </summary>
    public static async Task<List<string>> GetManualFilesAsync(IModStorage storage, InstalledMods installed, CancellationToken cancellationToken = default)
    {
        HashSet<string> owned = new(installed.Mods.SelectMany(m => m.Files.Keys), StringComparer.OrdinalIgnoreCase);
        List<string> manual = [];
        foreach (string folder in new[] { ModLayout.ModsFolder, ModLayout.PluginsFolder })
        {
            foreach (string name in await storage.ListAsync(folder, cancellationToken).ConfigureAwait(false))
            {
                if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !owned.Contains($"{folder}/{name}"))
                    manual.Add($"{folder}/{name}");
            }
        }
        return manual;
    }

    public async Task InstallAsync(IReadOnlyList<ModEntry> mods, string gameName, IProgress<ModProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        foreach (ModEntry mod in mods)
        {
            if (mod.Blocker != null)
                throw new InvalidOperationException($"{mod.Name} can't be installed: {mod.Blocker.Text}");
        }

        InstalledMods installed = await GetInstalledAsync(storage, cancellationToken).ConfigureAwait(false);
        for (int i = 0; i < mods.Count; i++)
        {
            ModEntry mod = mods[i];
            void Report(string action, double fraction) => progress?.Report(new(mod.Name, i + 1, mods.Count, action, fraction));

            string work = Path.Combine(tempDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                logger.Info($"Installing {mod.Name} {mod.Version} from {mod.Source.DisplayName}");
                string download = mod.LocalFile ?? Path.Combine(work, "download");
                if (mod.LocalFile == null)
                    await DownloadAsync(mod.Listing, download, fraction => Report("Downloading", fraction * 0.8), cancellationToken).ConfigureAwait(false);

                Report("Unpacking", 0.8);
                Dictionary<string, string> files = Unpack(mod, download, work, gameName);

                Report("Copying", 0.9);
                await PlaceAsync(mod, files, installed, work, cancellationToken).ConfigureAwait(false);
                Report("Done", 1);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new ModInstallException($"{mod.Name} couldn't be installed: {ex.Message}", ex);
            }
            finally
            {
                Directory.Delete(work, true);
            }
        }
    }

    /// <summary>
    /// Removes a mod's files. UserData files changed since they were installed are kept.
    /// </summary>
    public async Task RemoveAsync(string id, CancellationToken cancellationToken = default)
    {
        InstalledMods installed = await GetInstalledAsync(storage, cancellationToken).ConfigureAwait(false);
        InstalledMod mod = installed.Mods.FirstOrDefault(m => m.Id == id) ?? throw new InvalidOperationException("That mod isn't installed anymore.");

        logger.Info($"Removing {mod.Name} {mod.Version}");
        HashSet<string> changed = await GetChangedUserDataAsync(mod.Files, cancellationToken).ConfigureAwait(false);
        await storage.DeleteAsync(mod.Files.Keys.Where(f => !changed.Contains(f)).ToList(), cancellationToken).ConfigureAwait(false);
        installed.Mods.Remove(mod);
        await SaveAsync(installed, cancellationToken).ConfigureAwait(false);
    }

    private async Task PlaceAsync(ModEntry mod, Dictionary<string, string> files, InstalledMods installed, string work, CancellationToken cancellationToken)
    {
        List<InstalledMod> previous = installed.Mods.Where(m => Same(m.Id, mod.Id) || mod.Replaces.Any(r => Same(r, m.Id))).ToList();

        foreach (InstalledMod other in installed.Mods.Except(previous))
        {
            string? shared = other.Files.Keys.FirstOrDefault(f => files.Keys.Any(k => Same(k, f)));
            if (shared != null)
                throw new InvalidOperationException($"{other.Name} already has a file named {shared}. Remove {other.Name} first.");
        }

        Dictionary<string, string> oldFiles = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, string hash) in previous.SelectMany(m => m.Files))
            oldFiles[path] = hash;

        // Settings and the like: keep what the user (or the mod) changed
        Dictionary<string, string> expected = files.Keys.Where(IsUserData).ToDictionary(f => f, f => oldFiles.GetValueOrDefault(f, ""));
        foreach ((string path, string hash) in oldFiles.Where(f => IsUserData(f.Key)))
            expected.TryAdd(path, hash);
        HashSet<string> keep = await GetChangedUserDataAsync(expected, cancellationToken).ConfigureAwait(false);
        foreach (string path in keep)
            logger.Info($"Keeping your version of {path}");

        Dictionary<string, string> hashes = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, string local) in files)
        {
            await using FileStream stream = File.OpenRead(local);
            hashes[path] = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }

        Dictionary<string, string> write = files.Where(f => !keep.Contains(f.Key)).ToDictionary();
        await storage.WriteAsync(write, cancellationToken).ConfigureAwait(false);
        foreach (string path in write.Keys)
            logger.Debug($"Wrote {path}");
        // A single .dll updates part of a mod, the rest still belongs to it
        if (mod.LocalFile?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) == true)
        {
            foreach ((string path, string hash) in oldFiles)
                hashes.TryAdd(path, hash);
        }
        await storage.DeleteAsync(oldFiles.Keys.Where(f => !hashes.ContainsKey(f) && !keep.Contains(f)).ToList(), cancellationToken).ConfigureAwait(false);

        foreach (InstalledMod old in previous)
            installed.Mods.Remove(old);
        installed.Mods.Add(new InstalledMod
        {
            Id = mod.Id,
            Name = mod.Name,
            Author = mod.Author,
            Version = mod.Version,
            Installed = DateTimeOffset.UtcNow,
            Dependencies = [.. mod.Dependencies],
            Files = new(hashes),
        });
        await SaveAsync(installed, cancellationToken, work).ConfigureAwait(false);
    }

    /// <summary>
    /// The UserData files that exist and differ from the given hashes.
    /// </summary>
    private async Task<HashSet<string>> GetChangedUserDataAsync(Dictionary<string, string> files, CancellationToken cancellationToken)
    {
        List<string> paths = files.Keys.Where(IsUserData).ToList();
        if (paths.Count == 0)
            return [];
        IReadOnlyDictionary<string, string> current = await storage.HashAsync(paths, cancellationToken).ConfigureAwait(false);
        return new(current.Where(c => files[c.Key] != c.Value).Select(c => c.Key), StringComparer.OrdinalIgnoreCase);
    }

    private async Task SaveAsync(InstalledMods installed, CancellationToken cancellationToken, string? work = null)
    {
        Directory.CreateDirectory(work ?? tempDirectory);
        string local = Path.Combine(work ?? tempDirectory, "installed.json");
        await File.WriteAllTextAsync(local, JsonSerializer.Serialize(installed, ModJson.Default.InstalledMods), cancellationToken).ConfigureAwait(false);
        await storage.WriteAsync(new Dictionary<string, string> { [RecordPath] = local }, cancellationToken).ConfigureAwait(false);
        File.Delete(local);
    }

    /// <returns>Targets in the MelonLoader folder and the local files to put there.</returns>
    private static Dictionary<string, string> Unpack(ModEntry mod, string download, string work, string gameName)
    {
        Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);
        if (mod.Listing.FileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            using FileStream dll = File.OpenRead(download);
            files[$"{ModAssembly.Read(dll).Folder}/{Path.GetFileName(mod.Listing.FileName)}"] = download;
            return files;
        }

        using ZipArchive zip = ZipFile.OpenRead(download);
        foreach (ModLayout.MappedFile file in ModLayout.Map(zip.Entries.Select(e => e.FullName), mod.Root, gameName))
        {
            // Numbered names, so nothing in the zip decides where files go on this machine
            string local = Path.Combine(work, files.Count.ToString());
            zip.GetEntry(file.Entry)!.ExtractToFile(local);

            string? target = file.Target;
            if (target == null)
            {
                using FileStream dll = File.OpenRead(local);
                target = $"{ModAssembly.Read(dll).Folder}/{file.Entry.Replace('\\', '/').Split('/')[^1]}";
            }
            if (!files.TryAdd(target, local))
                throw new InvalidDataException($"The download has {target} twice.");
        }

        // Modpacks and packages that moved only have dependencies
        if (files.Count == 0 && mod.Dependencies.Count == 0)
            throw new InvalidDataException("the download has no mod files in it.");
        return files;
    }

    private async Task DownloadAsync(ModListing listing, string path, Action<double> report, CancellationToken cancellationToken)
    {
        logger.Debug($"Downloading [ {listing.Download} ]");
        using HttpResponseMessage response = await client.GetAsync(listing.Download, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"the download failed with HTTP {(int)response.StatusCode}.", null, response.StatusCode);

        long total = response.Content.Headers.ContentLength ?? listing.Size, done = 0;
        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using FileStream destination = File.Create(path);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            done += read;
            if (total > 0)
                report(Math.Min(1, (double)done / total));
        }
    }

    private static bool IsUserData(string path) => path.StartsWith(ModLayout.UserDataFolder + "/", StringComparison.OrdinalIgnoreCase);
    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A mod couldn't be installed. The message is meant for the user.
/// </summary>
public sealed class ModInstallException(string message, Exception inner) : Exception(message, inner);
