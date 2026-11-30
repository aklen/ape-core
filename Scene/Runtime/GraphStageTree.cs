using System.Text.Json.Serialization;
using Ape.Core.Graph;

namespace Ape.Core.Scene.Runtime;

/// <summary>Turns flattened <c>parent/child</c> stage ids into a nested object for the scene document.</summary>
public static class GraphStageTree
{
    public static Dictionary<string, GraphStageNodeDto> From(IReadOnlyList<GraphStageSnapshot> stages)
    {
        var root = new Dictionary<string, GraphStageNodeDto>(StringComparer.Ordinal);
        foreach (var stage in stages)
        {
            if (string.IsNullOrEmpty(stage.Id))
                continue;

            var parts = stage.Id.Split('/');
            var cursor = root;
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (part.Length == 0)
                    continue;
                if (!cursor.TryGetValue(part, out var node))
                {
                    node = new GraphStageNodeDto();
                    cursor[part] = node;
                }

                var last = i == parts.Length - 1;
                if (last)
                {
                    node.Enabled = stage.Enabled;
                    break;
                }

                node.Children ??= new Dictionary<string, GraphStageNodeDto>(StringComparer.Ordinal);
                cursor = node.Children;
            }
        }

        return root;
    }
}

public sealed class GraphStageNodeDto
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, GraphStageNodeDto>? Children { get; set; }
}
