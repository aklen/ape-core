using System.Text.Json;
using System.Text.Json.Serialization;
using Ape.Core.Graph;

namespace Ape.Core.Scene.Runtime;

/// <summary>Canonical JSON document stored on <see cref="GraphRuntimeEntity.TreeJson"/>.</summary>
public sealed class GraphRuntimeDocument
{
    public string OwnerId { get; init; } = "";

    public string PlanName { get; init; } = "";

    public GraphRuntimeHsmDocument Hsm { get; init; } = new();

    public IReadOnlyList<string> PendingEvents { get; init; } = [];

    public Dictionary<string, GraphStageNodeDto> Stages { get; init; } = new(StringComparer.Ordinal);

    public static GraphRuntimeDocument From(GraphRuntimeSnapshot snapshot) =>
        new()
        {
            OwnerId = snapshot.OwnerId,
            PlanName = snapshot.PlanName,
            Hsm = new GraphRuntimeHsmDocument
            {
                Current = snapshot.CurrentState,
                States = snapshot.HsmStates,
            },
            PendingEvents = snapshot.PendingEvents,
            Stages = GraphStageTree.From(snapshot.Stages),
        };

    public static string Serialize(GraphRuntimeSnapshot snapshot) =>
        JsonSerializer.Serialize(From(snapshot), JsonOptions);

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

public sealed class GraphRuntimeHsmDocument
{
    public string Current { get; init; } = "";

    public IReadOnlyList<string> States { get; init; } = [];
}
