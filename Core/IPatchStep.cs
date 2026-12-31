using System.Threading;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core;

internal interface IPatchStep
{
    /// <summary>
    /// Human readable name, used for logs and progress reporting.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Runs the step. Steps must not block on async work (no .Wait()/.Result): on single-threaded hosts such as
    /// WebAssembly that deadlocks.
    /// </summary>
    Task<bool> RunAsync(Patcher patcher, CancellationToken cancellationToken);
}

/// <summary>
/// Base for steps that do purely synchronous work.
/// </summary>
internal abstract class SyncPatchStep : IPatchStep
{
    public abstract string Name { get; }

    public Task<bool> RunAsync(Patcher patcher, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Run(patcher));
    }

    protected abstract bool Run(Patcher patcher);
}
