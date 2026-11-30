using Ape.Core.Runtime.Plugin.Models;

namespace Ape.Core.Runtime.Plugin;

/// <summary>Read-only plugin lifecycle snapshot. Filled after <c>PluginManager</c> exists.</summary>
public interface IPluginStatusSource
{
    IReadOnlyList<PluginStatus> GetPluginStatuses();
}
