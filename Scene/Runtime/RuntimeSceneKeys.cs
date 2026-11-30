using System.Text;

namespace Ape.Core.Scene.Runtime;

/// <summary>
/// Canonical ids and type ids for Core diagnostics under <see cref="SystemDiagnosticsPrefix"/>.
/// Entity dictionary keys are slash paths without a leading slash; node unique paths add it.
/// </summary>
public static class RuntimeSceneKeys
{
    /// <summary>Shared ops namespace with module diagnostics (e.g. network).</summary>
    public const string SystemDiagnosticsPrefix = "system/diagnostics";

    /// <summary>Core runtime introspection: graphs, plugins, services.</summary>
    public const string Root = SystemDiagnosticsPrefix + "/runtime";

    public const string GraphTypeId = "ape.runtime.graph";

    public const string PluginTypeId = "ape.runtime.plugin";

    public const string ServiceTypeId = "ape.runtime.service";

    public static string Graph(string ownerId, string planName) =>
        $"{Root}/graphs/{Segment(ownerId)}/{Segment(planName)}";

    public static string Plugin(string pluginId) =>
        $"{Root}/plugins/{Segment(pluginId)}";

    public static string Service(string serviceId) =>
        $"{Root}/services/{Segment(serviceId)}";

    public static bool IsRuntimeKey(string? key)
    {
        if (string.IsNullOrEmpty(key))
            return false;
        var value = key[0] == '/' ? key[1..] : key;
        return value.Equals(Root, StringComparison.Ordinal)
               || value.StartsWith(Root + "/", StringComparison.Ordinal);
    }

    public static string UniquePath(string key) =>
        key.StartsWith('/') ? key : "/" + key;

    public static string Segment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "_";

        var trimmed = value.Trim();
        var buffer = new StringBuilder(trimmed.Length);
        foreach (var ch in trimmed)
        {
            buffer.Append(ch is '/' or '\\' or '\n' or '\r' ? '_' : ch);
        }

        return buffer.Length == 0 ? "_" : buffer.ToString();
    }
}