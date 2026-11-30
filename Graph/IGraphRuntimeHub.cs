namespace Ape.Core.Graph;

/// <summary>
/// Process-wide live graph index. <see cref="FrozenPlan{TScratch}.InitRuntime"/> attaches automatically
/// when <see cref="GraphRuntimeHub.Current"/> is set and <see cref="PlanRuntime.OwnerId"/> is non-empty.
/// </summary>
public interface IGraphRuntimeHub
{
    void Attach<TScratch>(FrozenPlan<TScratch> plan, PlanRuntime runtime);

    IReadOnlyList<GraphRuntimeSnapshot> Snapshot();

    void Clear();
}
