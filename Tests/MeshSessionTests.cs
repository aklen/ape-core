using System.Net;
using Ape.Core.Config.Models;
using Ape.Core.Network;
using Ape.Core.Replication.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Ape.Core.Tests;

public class MeshSessionTests
{
    [Fact]
    public void A_lone_session_is_kept_and_the_greater_id_owns_the_dial()
    {
        Assert.Equal(SessionChoice.KeepNew, SessionChoiceRules.Choose(null, true, "bbbb", "aaaa"));
        Assert.Equal(SessionChoice.KeepNew, SessionChoiceRules.Choose(null, true, "aaaa", "bbbb"));
        Assert.Equal(SessionChoice.KeepNew, SessionChoiceRules.Choose(false, true, "bbbb", "aaaa"));
        Assert.Equal(SessionChoice.KeepExisting, SessionChoiceRules.Choose(true, false, "bbbb", "aaaa"));
        Assert.Equal(SessionChoice.KeepNew, SessionChoiceRules.Choose(true, false, "aaaa", "bbbb"));
        Assert.Equal("aaa", SessionChoiceRules.PeerKey("uuid:aaa::urn:ape:device:core:1"));
        Assert.True(SessionChoiceRules.Opens("bbbb", "aaaa"));
        Assert.False(SessionChoiceRules.Opens("aaaa", "bbbb"));
    }

    [Fact]
    public void Accept_rules_filter_sockets_and_principals()
    {
        var any = AdmitPolicy.AllowAll();
        Assert.True(any.AllowsSocket(Endpoint("10.0.0.2", 9050)));
        Assert.True(any.AllowsPrincipal("abcd"));

        var listed = AdmitPolicy.From(["10.0.0.2", "10.0.0.3:19151", "10.8.0.0/24", "10.9.*.4", "principal:AbC"]);
        Assert.True(listed.AllowsSocket(Endpoint("10.0.0.2", 1)));
        Assert.False(listed.AllowsSocket(Endpoint("10.0.0.3", 1)));
        Assert.True(listed.AllowsSocket(Endpoint("10.0.0.3", 19151)));
        Assert.True(listed.AllowsSocket(Endpoint("10.8.0.9", 9050)));
        Assert.True(listed.AllowsSocket(Endpoint("10.9.1.4", 9050)));
        Assert.False(listed.AllowsSocket(Endpoint("10.1.0.1", 9050)));
        Assert.True(listed.AllowsPrincipal("abc"));
        Assert.False(listed.AllowsPrincipal("ffff"));

        var principals = AdmitPolicy.From(["principal:abc"]);
        Assert.True(principals.AllowsSocket(Endpoint("192.0.2.1", 9)));
        Assert.False(principals.AllowsPrincipal("nope"));

        var nobody = AdmitPolicy.From([]);
        Assert.False(nobody.AllowsSocket(Endpoint("127.0.0.1", 1)));
        Assert.True(AdmitPolicy.MatchesAny(["10.0.0.5", "10.8.0.0/24"], IPAddress.Parse("10.8.0.3"), 9050));
        Assert.False(AdmitPolicy.MatchesAny(["principal:abc"], IPAddress.Parse("10.8.0.3"), 9050));
    }

    [Fact]
    public void A_named_principal_and_a_star_may_read_the_path()
    {
        var section = new ConfigNode();
        var rule = new ConfigNode();
        rule.SetString("path", "markers/*");
        var listed = rule.GetObject("whitelist").GetObject("AbCd");
        listed.SetArray("privileges", ["read"]);
        var open = new ConfigNode();
        open.SetString("path", "public/*");
        open.GetObject("whitelist").GetObject("*").SetArray("privileges", ["read"]);
        section.GetObject("authentication").PushArrayElement("rules", rule);
        section.GetObject("authentication").PushArrayElement("rules", open);

        var access = new ReplicaAccessControlService(section);
        access.Initialize(new ServiceCollection().BuildServiceProvider());
        access.RegisterPeer("slot-1");

        Assert.False(access.TrySubscribe("slot-1", "markers/lamp", out _));
        access.NotePrincipal("slot-1", "ABCD");
        Assert.True(access.TrySubscribe("slot-1", "markers/lamp", out _));
        Assert.True(access.TrySubscribe("slot-1", "public/board", out _));
        Assert.False(access.HasPrivilege("slot-1", "secret/note", "read"));

        access.NotePrincipal("slot-1", "ffff");
        Assert.False(access.HasPrivilege("slot-1", "markers/lamp", "read"));
        Assert.True(access.HasPrivilege("slot-1", "public/board", "read"));
    }

    private static IPEndPoint Endpoint(string host, int port) => new(IPAddress.Parse(host), port);
}
