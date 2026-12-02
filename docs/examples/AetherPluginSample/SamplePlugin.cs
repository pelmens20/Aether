using Aether.Plugins;

namespace Aether.Plugin.Sample;

/// <summary>
/// Minimal opt-in plugin used to validate Aether's plugin lifecycle.
/// Place the built DLL + plugin.json into %LOCALAPPDATA%\Aether\Plugins\sample.hello\
/// </summary>
public sealed class SamplePlugin : IAetherPlugin
{
    public string Id => "sample.hello";
    public string Name => "Sample Hello";

    public Task InitializeAsync(AetherPluginContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.LogInfo("Sample plugin initialized successfully.");
        return Task.CompletedTask;
    }

    public Task ShutdownAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}
