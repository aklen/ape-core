using System.Collections.Concurrent;

namespace Ape.Core.Graph;

/// <summary>
/// Default <see cref="IGraphRuntimeHub"/>. Holds plans strongly and runtimes weakly so a stopped
/// plugin drops out of snapshots without an explicit detach.
/// </summary>
public sealed class GraphRuntimeHub : IGraphRuntimeHub
{
    private readonly ConcurrentDictionary<string, IAttachment> _attachments = new(StringComparer.Ordinal);

    /// <summary>
    /// Set by Core diagnostics during host start; cleared on stop.
    /// <see cref="FrozenPlan{TScratch}.InitRuntime"/> writes here when non-null and the runtime has an owner.
    /// </summary>
    public static GraphRuntimeHub? Current { get; internal set; }

    public void Attach<TScratch>(FrozenPlan<TScratch> plan, PlanRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(runtime);
        if (string.IsNullOrWhiteSpace(runtime.OwnerId))
            return;
        var owner = runtime.OwnerId.Trim();
        var key = owner + "\n" + plan.Name;
        _attachments[key] = new Attachment<TScratch>(owner, plan, runtime);
    }

    public IReadOnlyList<GraphRuntimeSnapshot> Snapshot()
    {
        List<GraphRuntimeSnapshot>? live = null;
        foreach (var pair in _attachments)
        {
            var captured = pair.Value.TryCapture();
            if (captured is null)
            {
                _attachments.TryRemove(pair.Key, out _);
                continue;
            }

            live ??= new List<GraphRuntimeSnapshot>();
            live.Add(captured);
        }

        if (live is null || live.Count == 0)
            return [];

        live.Sort(static (a, b) =>
        {
            var owner = string.CompareOrdinal(a.OwnerId, b.OwnerId);
            return owner != 0 ? owner : string.CompareOrdinal(a.PlanName, b.PlanName);
        });
        return live;
    }

    public void Clear() => _attachments.Clear();

    private interface IAttachment
    {
        GraphRuntimeSnapshot? TryCapture();
    }

    private sealed class Attachment<TScratch>(
        string ownerId,
        FrozenPlan<TScratch> plan,
        PlanRuntime runtime) : IAttachment
    {
        private readonly WeakReference<PlanRuntime> _runtime = new(runtime);

        public GraphRuntimeSnapshot? TryCapture()
        {
            if (!_runtime.TryGetTarget(out var rt))
                return null;
            return plan.Capture(rt, ownerId);
        }
    }
}
