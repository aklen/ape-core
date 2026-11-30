using System.Numerics;
using System.Text.Json;
using Ape.Core.Determinism;
using Ape.Core.Graph;
using Ape.Core.Logging;
using Ape.Core.Scene;
using Ape.Core.Scene.Commit;
using Ape.Core.Scene.Runtime;
using Microsoft.Extensions.DependencyInjection;

namespace Ape.Core.Tests;

[Collection("RuntimeDiagnostics")]
public sealed class RuntimeDiagnosticsTests
{
    private struct Scratch
    {
        public int Value;
    }

    private sealed class IncStage : IStage<Scratch>
    {
        public string Id { get; }

        public IncStage(string id) => Id = id;

        public void Execute(ref Scratch scratch) => scratch.Value++;
    }

    [Fact]
    public void InitRuntime_without_owner_is_not_projected()
    {
        var previous = GraphRuntimeHub.Current;
        var hub = new GraphRuntimeHub();
        GraphRuntimeHub.Current = hub;
        try
        {
            var plan = CompileDemo();
            var anonymous = new PlanRuntime();
            plan.InitRuntime(ref anonymous);
            Assert.Empty(hub.Snapshot());

            hub.Attach(plan, anonymous);
            Assert.Empty(hub.Snapshot());

            var owned = new PlanRuntime { OwnerId = "demo-owner" };
            plan.InitRuntime(ref owned);
            var snap = Assert.Single(hub.Snapshot());
            Assert.Equal("demo-owner", snap.OwnerId);
            Assert.Equal("demo", snap.PlanName);
        }
        finally
        {
            GraphRuntimeHub.Current = previous;
        }
    }

    [Fact]
    public void Hub_snapshots_hsm_after_tick_and_drops_dead_runtime()
    {
        var hub = new GraphRuntimeHub();
        var plan = CompileDemo();
        var rt = new PlanRuntime { OwnerId = "demo-owner" };
        plan.InitRuntime(ref rt);
        hub.Attach(plan, rt);
        rt.EnqueueEvent("go");
        var scratch = new Scratch();
        plan.Tick(ref scratch, ref rt);

        var snap = Assert.Single(hub.Snapshot());
        Assert.Equal("demo-owner", snap.OwnerId);
        Assert.Equal("demo", snap.PlanName);
        Assert.Equal("Run", snap.CurrentState);
        Assert.Contains(snap.Stages, s => s.Id == "decode/parse" && s.Enabled);
        Assert.Contains(snap.Stages, s => s.Id == "watch" && !s.Enabled);
    }

    [Fact]
    public void Stage_tree_nests_qualified_ids()
    {
        var tree = GraphStageTree.From(
        [
            new GraphStageSnapshot("watch", false),
            new GraphStageSnapshot("decode/parse", true),
            new GraphStageSnapshot("decode/demux", false),
        ]);

        Assert.False(tree["watch"].Enabled);
        Assert.Null(tree["watch"].Children);
        Assert.True(tree["decode"].Children!["parse"].Enabled);
        Assert.False(tree["decode"].Children!["demux"].Enabled);
    }

    [Fact]
    public void Publisher_replays_projection_after_discarded_frame()
    {
        var sp = BuildDiagnosticsHost();
        try
        {
            sp.GetRequiredService<IFrameParticipantRegistry>().Register(new ThrowOnceParticipant());
            var scene = sp.GetRequiredService<ISceneManager>();
            var runner = sp.GetRequiredService<IHostFrameRunner>();
            var plan = CompileDemo();
            var rt = new PlanRuntime { OwnerId = "owner" };
            plan.InitRuntime(ref rt);
            var key = RuntimeSceneKeys.Graph("owner", "demo");

            var failed = runner.RunNextFrame();
            Assert.Equal(HostFrameStatus.Failed, failed.Status);
            Assert.Null(scene.GetEntity(key));

            var applied = runner.RunNextFrame();
            Assert.Equal(HostFrameStatus.Applied, applied.Status);
            Assert.NotNull(scene.GetEntity(key));
        }
        finally
        {
            GraphRuntimeHub.Current = null;
        }
    }

    [Fact]
    public void Publisher_replays_stale_row_after_failed_update()
    {
        var sp = BuildDiagnosticsHost();
        try
        {
            var boom = new ArmableThrowParticipant();
            sp.GetRequiredService<IFrameParticipantRegistry>().Register(boom);
            var scene = sp.GetRequiredService<ISceneManager>();
            var runner = sp.GetRequiredService<IHostFrameRunner>();
            var plan = CompileDemo();
            var rt = new PlanRuntime { OwnerId = "owner" };
            plan.InitRuntime(ref rt);
            var key = RuntimeSceneKeys.Graph("owner", "demo");

            Assert.Equal(HostFrameStatus.Applied, runner.RunNextFrame().Status);
            Assert.Equal("Idle", Assert.IsType<GraphRuntimeEntity>(scene.GetEntity(key)).CurrentState);

            rt.EnqueueEvent("go");
            var scratch = new Scratch();
            plan.Tick(ref scratch, ref rt);
            boom.Armed = true;
            Assert.Equal(HostFrameStatus.Failed, runner.RunNextFrame().Status);
            Assert.Equal("Idle", Assert.IsType<GraphRuntimeEntity>(scene.GetEntity(key)).CurrentState);

            Assert.Equal(HostFrameStatus.Applied, runner.RunNextFrame().Status);
            Assert.Equal("Run", Assert.IsType<GraphRuntimeEntity>(scene.GetEntity(key)).CurrentState);
        }
        finally
        {
            GraphRuntimeHub.Current = null;
        }
    }

    [Fact]
    public void Publisher_projects_graph_delta_only_and_digest_ignores_runtime()
    {
        var sp = BuildDiagnosticsHost();
        try
        {
            var scene = sp.GetRequiredService<ISceneManager>();
            var runner = sp.GetRequiredService<IHostFrameRunner>();
            var log = sp.GetRequiredService<ILogger>();

            var before = SceneStateDigest.Capture(scene);

            var plan = CompileDemo();
            var rt = new PlanRuntime { OwnerId = "owner" };
            plan.InitRuntime(ref rt);

            runner.RunNextFrame();
            var key = RuntimeSceneKeys.Graph("owner", "demo");
            var entity = Assert.IsType<GraphRuntimeEntity>(scene.GetEntity(key));
            Assert.Equal("Idle", entity.CurrentState);
            Assert.True(entity.DoNotReplicate);
            Assert.Equal(RuntimeSceneKeys.UniquePath(key), entity.UniquePath);

            var tree = JsonSerializer.Deserialize<GraphRuntimeDocument>(entity.TreeJson, GraphRuntimeDocument.JsonOptions);
            Assert.NotNull(tree);
            Assert.Equal("Idle", tree.Hsm.Current);
            Assert.Contains("decode", tree.Stages.Keys);

            SceneCommitApplicator.Apply(scene, new CreateSceneNodeCommitRequest("lamp", "o", Vector3.Zero), log);
            var domainDigest = SceneStateDigest.Capture(scene);
            Assert.NotEqual(before, domainDigest);

            rt.EnqueueEvent("go");
            var scratch = new Scratch();
            plan.Tick(ref scratch, ref rt);
            runner.RunNextFrame();
            Assert.Equal("Run", Assert.IsType<GraphRuntimeEntity>(scene.GetEntity(key)).CurrentState);

            var afterRuntime = SceneStateDigest.Capture(scene);
            Assert.Equal(domainDigest, afterRuntime);
        }
        finally
        {
            GraphRuntimeHub.Current = null;
        }
    }

    private sealed class ArmableThrowParticipant : IDeterministicFrameParticipant
    {
        public bool Armed { get; set; }

        public string ParticipantId => "test.boom.armable";

        public FramePhase Phase => FramePhase.Publish;

        public int Order => int.MaxValue - 1;

        public void OnHostFrame(in FrameContext context, IFrameCommitBatch commits)
        {
            if (!Armed)
                return;
            Armed = false;
            throw new InvalidOperationException("boom");
        }
    }

    private sealed class ThrowOnceParticipant : IDeterministicFrameParticipant
    {
        private int _thrown;

        public string ParticipantId => "test.boom";

        public FramePhase Phase => FramePhase.Publish;

        public int Order => int.MaxValue;

        public void OnHostFrame(in FrameContext context, IFrameCommitBatch commits)
        {
            if (Interlocked.Exchange(ref _thrown, 1) == 0)
                throw new InvalidOperationException("boom");
        }
    }

    private static FrozenPlan<Scratch> CompileDemo() =>
        new ComponentGraph<Scratch>("demo")
            .Add(new IncStage("watch"))
            .Add(new ComponentGraph<Scratch>("decode")
                .Add(new IncStage("parse")))
            .Hsm(h => h
                .State("Idle")
                .State("Run", "decode")
                .On("Idle", "go", "Run"))
            .Compile();

    private static IServiceProvider BuildDiagnosticsHost()
    {
        var sp = SceneIntegrationServices.Build(includeSceneCommitPipeline: true);
        var diagnostics = new RuntimeDiagnosticsService();
        diagnostics.Initialize(sp);
        diagnostics.Start(CancellationToken.None);
        return sp;
    }
}
