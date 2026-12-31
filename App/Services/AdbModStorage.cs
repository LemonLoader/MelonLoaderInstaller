using AdvancedSharpAdbClient.Models;
using MelonLoader.Installer.Core.Mods;

namespace MelonLoader.Installer.App.Services;

/// <summary>
/// A game's MelonLoader folder on a device connected over ADB. Stays with that device if another one gets selected.
/// </summary>
internal sealed class AdbModStorage(DeviceData device, string root) : IModStorage
{
    // adb's shell command length is limited
    private const int MaxCommandLength = 8000;

    public async Task<string?> ReadTextAsync(string path, CancellationToken cancellationToken = default)
    {
        string text = await Run($"if [ -f {Quote(path)} ]; then cat {Quote(path)}; fi", cancellationToken);
        return text.Length == 0 ? null : text;
    }

    public async Task WriteAsync(IReadOnlyDictionary<string, string> files, CancellationToken cancellationToken = default)
    {
        foreach (string folders in Batch(files.Keys.Select(f => Path.GetDirectoryName(f)!.Replace('\\', '/')).Distinct()))
            await Run($"mkdir -p {folders}", cancellationToken);

        foreach ((string target, string local) in files)
        {
            string part = target + ".part";
            try
            {
                await ADBManager.PushFile(device, local, $"{root}/{part}", cancellationToken);
                await Run($"mv -f {Quote(part)} {Quote(target)}", cancellationToken);
            }
            catch
            {
                await ADBManager.RunShell($"rm -f {Quote(part)}", throwOnError: false, device: device);
                throw;
            }
        }
    }

    public async Task DeleteAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default)
    {
        foreach (string files in Batch(paths))
            await Run($"rm -f {files}", cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, string>> HashAsync(IReadOnlyCollection<string> paths, CancellationToken cancellationToken = default)
    {
        Dictionary<string, string> hashes = [];
        foreach (string files in Batch(paths))
        {
            string output = await Run($"for f in {files}; do if [ -f \"$f\" ]; then sha256sum \"$f\" || exit 1; fi; done", cancellationToken);
            foreach (string line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = line.Split("  ", 2);
                if (parts.Length != 2 || parts[0].Length != 64 || !parts[1].StartsWith(root + "/", StringComparison.Ordinal))
                    throw new IOException($"Unexpected sha256sum output: {line}");
                hashes[parts[1][(root.Length + 1)..]] = parts[0];
            }
        }
        return hashes;
    }

    public async Task<IReadOnlyList<string>> ListAsync(string folder, CancellationToken cancellationToken = default) =>
        (await Run($"if [ -d {Quote(folder)} ]; then ls -1 {Quote(folder)}; fi", cancellationToken))
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private Task<string> Run(string command, CancellationToken cancellationToken) => ADBManager.RunShell(command, device: device, cancellationToken: cancellationToken);

    private string Quote(string path) => "'" + $"{root}/{path}".Replace("'", "'\\''") + "'";

    private IEnumerable<string> Batch(IEnumerable<string> paths)
    {
        System.Text.StringBuilder batch = new();
        foreach (string path in paths.Select(Quote))
        {
            if (batch.Length > 0 && batch.Length + path.Length > MaxCommandLength)
            {
                yield return batch.ToString();
                batch.Clear();
            }
            batch.Append(path).Append(' ');
        }
        if (batch.Length > 0)
            yield return batch.ToString();
    }
}
