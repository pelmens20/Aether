using System.Threading;
using System.Threading.Tasks;

namespace Aether.Plugins;

/// <summary>
/// Contract for local trusted Aether plugins (Stage 3.7+).
/// Implementations must be public, concrete, and have a public parameterless constructor.
/// A manifest may opt into an isolated Aether worker process; the default remains in-process
/// for backward compatibility. Isolated plugins receive only the existing context contract.
/// The host invokes constructors, Id getters, InitializeAsync and ShutdownAsync away from
/// the WPF UI thread. Implementations must not assume a WPF SynchronizationContext; use
/// Application.Current.Dispatcher explicitly for UI work. This is timeout protection, not sandboxing.
/// </summary>
public interface IAetherPlugin
{
    /// <summary>Stable id that must match the plugin.json "id" and the plugin folder name.</summary>
    string Id { get; }

    /// <summary>Human-readable display name.</summary>
    string Name { get; }

    /// <summary>Called once when enabled; invoked from a worker context with no guaranteed UI synchronization context.</summary>
    Task InitializeAsync(AetherPluginContext context, CancellationToken cancellationToken);

    /// <summary>Called during host shutdown; invoked from a worker context with a bounded host wait.</summary>
    Task ShutdownAsync(CancellationToken cancellationToken);
}
