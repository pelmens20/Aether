using System.Text.Json.Serialization;

namespace Aether.Plugins;

/// <summary>
/// Deserialized content of plugin.json. Fields match docs/07_PLUGINS.md.
/// </summary>
public sealed class PluginManifest
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("entryAssembly")]
    public string EntryAssembly { get; set; } = "";

    [JsonPropertyName("entryType")]
    public string EntryType { get; set; } = "";

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    /// <summary>
    /// Existing manifests default to in-process execution for backward compatibility.
    /// New plugins should opt into "isolated" to run in a separate Aether worker process.
    /// </summary>
    [JsonPropertyName("executionMode")]
    public string ExecutionMode { get; set; } = "inProcess";
}
