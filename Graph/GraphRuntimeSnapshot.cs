namespace Ape.Core.Graph;

/// <summary>One compiled stage in a live plan snapshot.</summary>
public readonly record struct GraphStageSnapshot(string Id, bool Enabled);

/// <summary>
/// Immutable capture of a <see cref="FrozenPlan{TScratch}"/> plus its <see cref="PlanRuntime"/>.
/// Nested authoring is already flattened; <see cref="Stages"/> ids keep the <c>parent/child</c> path.
/// </summary>
public sealed class GraphRuntimeSnapshot
{
    public GraphRuntimeSnapshot(
        string ownerId,
        string planName,
        string currentState,
        IReadOnlyList<string> hsmStates,
        IReadOnlyList<string> pendingEvents,
        IReadOnlyList<GraphStageSnapshot> stages)
    {
        OwnerId = ownerId ?? "";
        PlanName = planName ?? "";
        CurrentState = currentState ?? "";
        HsmStates = hsmStates ?? [];
        PendingEvents = pendingEvents ?? [];
        Stages = stages ?? [];
        Fingerprint = BuildFingerprint(CurrentState, PendingEvents, Stages);
    }

    public string OwnerId { get; }

    public string PlanName { get; }

    public string CurrentState { get; }

    public IReadOnlyList<string> HsmStates { get; }

    public IReadOnlyList<string> PendingEvents { get; }

    public IReadOnlyList<GraphStageSnapshot> Stages { get; }

    /// <summary>Stable delta key. Not part of the scene document.</summary>
    public string Fingerprint { get; }

    private static string BuildFingerprint(
        string currentState,
        IReadOnlyList<string> pendingEvents,
        IReadOnlyList<GraphStageSnapshot> stages)
    {
        var length = currentState.Length + 8 + pendingEvents.Count * 8 + stages.Count * 12;
        var sb = new System.Text.StringBuilder(length);
        sb.Append(currentState).Append('\n');
        foreach (var ev in pendingEvents)
            sb.Append(ev).Append('\n');
        foreach (var stage in stages)
        {
            sb.Append(stage.Id);
            sb.Append(stage.Enabled ? ":1\n" : ":0\n");
        }

        return sb.ToString();
    }
}
