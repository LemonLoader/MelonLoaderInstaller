using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core.Mods;

/// <summary>
/// A game's MelonLoader folder. All paths are relative to it and use forward slashes.
/// </summary>
public interface IModStorage
{
    /// <returns>Null if the file doesn't exist.</returns>
    Task<string?> ReadTextAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Copies files in (keys are targets, values local files), creating folders and replacing what's there. A file is
    /// never left half-written.
    /// </summary>
    Task WriteAsync(IReadOnlyDictionary<string, string> files, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes files; ones that don't exist are fine.
    /// </summary>
    Task DeleteAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default);

    /// <returns>Lowercase SHA-256 of each file that exists.</returns>
    Task<IReadOnlyDictionary<string, string>> HashAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default);

    /// <returns>Names of the files directly in a folder; empty if it doesn't exist.</returns>
    Task<IReadOnlyList<string>> ListAsync(string folder, CancellationToken cancellationToken = default);
}

/// <summary>
/// A MelonLoader folder this process can access directly.
/// </summary>
public sealed class LocalModStorage(string root) : IModStorage
{
    private string PathFor(string path) => Path.Combine(root, path);

    public async Task<string?> ReadTextAsync(string path, CancellationToken cancellationToken = default) =>
        File.Exists(PathFor(path)) ? await File.ReadAllTextAsync(PathFor(path), cancellationToken).ConfigureAwait(false) : null;

    public async Task WriteAsync(IReadOnlyDictionary<string, string> files, CancellationToken cancellationToken = default)
    {
        foreach ((string target, string source) in files)
        {
            string path = PathFor(target), part = path + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                await using (FileStream input = File.OpenRead(source))
                await using (FileStream output = File.Create(part))
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                File.Move(part, path, true);
            }
            finally
            {
                File.Delete(part);
            }
        }
    }

    public Task DeleteAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default)
    {
        foreach (string path in paths.Select(PathFor).Where(File.Exists))
            File.Delete(path);
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyDictionary<string, string>> HashAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default)
    {
        Dictionary<string, string> hashes = [];
        foreach (string path in paths.Where(p => File.Exists(PathFor(p))))
        {
            await using FileStream stream = File.OpenRead(PathFor(path));
            hashes[path] = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }
        return hashes;
    }

    public Task<IReadOnlyList<string>> ListAsync(string folder, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(Directory.Exists(PathFor(folder)) ? Directory.GetFiles(PathFor(folder)).Select(f => Path.GetFileName(f)).ToList() : []);
}
