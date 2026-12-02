using System;
using System.IO;
using Aether.Services;

namespace Aether.Plugins;

/// <summary>
/// Host-provided context for a plugin: isolated data folder and logging.
/// </summary>
public sealed class AetherPluginContext
{
    public string PluginId { get; }
    public string DataDirectory { get; }

    public AetherPluginContext(string pluginId, string dataDirectory)
    {
        PluginId = pluginId ?? throw new ArgumentNullException(nameof(pluginId));
        DataDirectory = dataDirectory ?? throw new ArgumentNullException(nameof(dataDirectory));
        Directory.CreateDirectory(DataDirectory);
    }

    public void LogInfo(string message) =>
        LogService.Info($"[Plugin:{PluginId}] {message}");

    public void LogWarn(string message) =>
        LogService.Warn($"[Plugin:{PluginId}] {message}");

    public void LogError(string message, Exception? ex = null)
    {
        if (ex is null)
            LogService.Error($"[Plugin:{PluginId}] {message}");
        else
            LogService.Error($"[Plugin:{PluginId}] {message}", ex);
    }
}
