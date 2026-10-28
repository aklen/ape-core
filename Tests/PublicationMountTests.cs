using Ape.Core.Config.Models;
using Ape.Core.Replication;
using Ape.Core.Replication.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Ape.Core.Tests;

public class PublicationMountTests
{
    [Fact]
    public void A_missing_publication_exports_everything_and_an_empty_one_exports_nothing()
    {
        Assert.True(ReplicaMount.Exports(null, "/PingNode"));
        Assert.False(ReplicaMount.Exports([], "/PingNode"));
        Assert.True(ReplicaMount.Exports(["/markers/**"], "markers/lamp"));
        Assert.False(ReplicaMount.Exports(["/markers/**"], "/PingNode"));
    }

    [Fact]
    public void A_mount_rewrites_self_and_an_omitted_destination_uses_the_owner()
    {
        var mounts = new List<ReplicaMount.Mount>
        {
            new("*", "/PingNode", "/self/shared/PingNode"),
            new("bbbb", "/Other", null),
        };
        Assert.Equal("/aaaa/shared/PingNode", ReplicaMount.Place(mounts, "aaaa", "bbbb", "/PingNode"));
        Assert.Equal("/bbbb/Other", ReplicaMount.Place(mounts, "aaaa", "bbbb", "/Other"));
        Assert.Null(ReplicaMount.Place(mounts, "aaaa", "cccc", "/Secret"));
        Assert.Null(ReplicaMount.Place(mounts, "aaaa", "aaaa", "/PingNode"));
        Assert.Equal("markers/lamp", ReplicaMount.Place([], "aaaa", "bbbb", "markers/lamp"));
    }

    [Fact]
    public void The_service_publishes_a_path_and_places_the_mount()
    {
        var section = new ConfigNode();
        section.GetObject("publication").SetArray("paths", ["/PingNode"]);
        var mount = new ConfigNode();
        mount.SetString("sourcePeer", "*");
        mount.SetString("sourcePath", "/PingNode");
        mount.SetString("destinationPath", "/self/shared/PingNode");
        section.GetObject("subscription").PushArrayElement("mounts", mount);

        var access = new ReplicaAccessControlService(section);
        access.Initialize(new ServiceCollection().BuildServiceProvider());
        access.RegisterPeer("slot");
        access.NotePrincipal("slot", "bbbb");

        Assert.True(access.Exports("/PingNode"));
        Assert.False(access.TrySubscribe("slot", "/secret", out _));
        Assert.Empty(access.GetSubscribedPeers("/secret")!);
        Assert.Equal("/local/shared/PingNode", access.Place("local", "bbbb", "/PingNode"));
        Assert.Equal(["/PingNode"], access.MountRequests("local", "bbbb"));
        Assert.Empty(access.MountRequests("local", "local"));
        Assert.Equal("/PingNode", access.SceneKeyFor("local", "self", "/PingNode"));
        Assert.Equal("/local/shared/PingNode", access.SceneKeyFor("local", "bbbb", "/PingNode"));
        Assert.Null(access.SceneKeyFor("local", "bbbb", "/secret"));
    }
}
