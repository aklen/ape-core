using Ape.Core.Runtime.Service;
using Ape.Core.Config.Models;
using Ape.Core.Logging;
using Ape.Core.Replication;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;

namespace Ape.Core.Replication.Services;

/// <summary>
/// Implements replica access control: subscription, authentication, authorization.
/// When no config: no-op (GetSubscribedPeers returns null = broadcast).
/// When config present: filters who receives replica updates; enforces auth at Subscribe time.
/// </summary>
public class ReplicaAccessControlService : IReplicaAccessControlService, ICoreService
{
    public string ServiceId => "core-replica-access-control";
    public string Name => "Replica Access Control";

    private ILogger? _logger;
    /// <summary><c>modules["Ape.Core.Replica"]</c>, or null when omitted (broadcast).</summary>
    private readonly IConfigNode? _moduleSection;

    /// <summary>peerId -> path patterns this peer subscribed to</summary>
    private readonly ConcurrentDictionary<string, HashSet<string>> _peerToPatterns = new();

    /// <summary>participantId -> peerId (for auth lookup; peerId used as participantId when no mapping)</summary>
    private readonly ConcurrentDictionary<string, string> _registeredPeers = new();

    /// <summary>Connection slot to the durable principal bound by the handshake.</summary>
    private readonly ConcurrentDictionary<string, string> _principals = new(StringComparer.Ordinal);

    private List<AuthRule> _authRules = new();
    private bool _hasSubscriptionConfig;
    private bool _hasAuthConfig;
    private bool _subscriptionExcludeMode;
    private List<string> _subscriptionPaths = new();
    private bool _hasPublication;
    private List<string> _publicationPaths = new();
    private readonly List<ReplicaMount.Mount> _mounts = new();

    /// <param name="modulesReplicaSection"><c>modules["Ape.Core.Replica"]</c> subtree, or null if omitted.</param>
    public ReplicaAccessControlService(IConfigNode? modulesReplicaSection = null)
    {
        _moduleSection = modulesReplicaSection;
    }

    public void Register(IServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton<IReplicaAccessControlService>(this);
    }

    public void Initialize(IServiceProvider services)
    {
        _logger = services.GetService<ILogger>();
        LoadConfig();
    }

    public void Start(CancellationToken cancellationToken) { }
    public void Stop() { }

    private void LoadConfig()
    {
        var cfg = _moduleSection;
        if (cfg == null)
        {
            _logger?.LogInfo("[ReplicaAccessControl] No config - broadcast mode (allow all)");
            return;
        }

        // Use TryGetChildObject so missing keys do not mutate the tree (GetObject creates empty nodes).
        if (!cfg.TryGetChildObject("subscription", out var subscriptionNode))
        {
            _subscriptionPaths = new List<string>();
            _subscriptionExcludeMode = false;
            _hasSubscriptionConfig = false;
        }
        else
        {
            _subscriptionPaths = subscriptionNode.GetStringArray("paths");
            _subscriptionExcludeMode = string.Equals(subscriptionNode.GetString("mode", "include"), "exclude", StringComparison.OrdinalIgnoreCase);
            _hasSubscriptionConfig = _subscriptionPaths.Count > 0;
            if (_hasSubscriptionConfig)
                _logger?.LogInfo($"[ReplicaAccessControl] Subscription config: {_subscriptionPaths.Count} path(s), mode={(_subscriptionExcludeMode ? "exclude" : "include")}");
        }

        _hasPublication = cfg.TryGetChildObject("publication", out var publicationNode);
        _publicationPaths = _hasPublication
            ? publicationNode!.GetStringArray("paths")
            : new List<string>();
        _mounts.Clear();
        _mounts.AddRange(LoadMounts(cfg));

        _authRules = new List<AuthRule>();
        if (cfg.TryGetChildObject("authentication", out var authNode) && authNode.HasKey("rules"))
        {
            var rulesArray = authNode.GetArray("rules");
            foreach (var ruleNode in rulesArray)
            {
                var path = ruleNode.GetString("path");
                if (string.IsNullOrEmpty(path)) continue;

                var whitelist = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                if (ruleNode.TryGetChildObject("whitelist", out var whitelistNode))
                {
                    foreach (var key in whitelistNode.Keys)
                    {
                        var participantNode = whitelistNode.GetObject(key);
                        var privs = participantNode.GetStringArray("privileges");
                        whitelist[key.Trim().ToLowerInvariant()] = new HashSet<string>(privs, StringComparer.OrdinalIgnoreCase);
                    }
                }

                var blacklist = new HashSet<string>(ruleNode.GetStringArray("blacklist"), StringComparer.OrdinalIgnoreCase);
                _authRules.Add(new AuthRule { Path = path, Whitelist = whitelist, Blacklist = blacklist });
            }
        }

        _hasAuthConfig = _authRules.Count > 0;
        if (_hasAuthConfig)
            _logger?.LogInfo($"[ReplicaAccessControl] Auth config: {_authRules.Count} rule(s)");
    }

    public void RegisterPeer(string peerId)
    {
        _registeredPeers[peerId] = peerId;
        _peerToPatterns.TryAdd(peerId, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        _logger?.LogDebug($"[ReplicaAccessControl] Registered peer: {peerId}");
    }

    public void UnregisterPeer(string peerId)
    {
        UnsubscribeAll(peerId);
        _registeredPeers.TryRemove(peerId, out _);
        _principals.TryRemove(peerId, out _);
        _logger?.LogDebug($"[ReplicaAccessControl] Unregistered peer: {peerId}");
    }

    public void NotePrincipal(string connectionId, string principalId)
    {
        if (string.IsNullOrEmpty(connectionId) || string.IsNullOrWhiteSpace(principalId))
            return;
        _principals[connectionId] = principalId.Trim().ToLowerInvariant();
    }

    public bool TrySubscribe(string peerId, string pathPattern, out string? denyReason, string requiredPrivilege = "read")
    {
        denyReason = null;
        if (!_registeredPeers.ContainsKey(peerId))
        {
            denyReason = "Peer not registered";
            return false;
        }

        if (!Exports(pathPattern))
        {
            denyReason = $"Path is not published: {pathPattern}";
            return false;
        }

        if (_hasAuthConfig && !HasPrivilege(peerId, pathPattern, requiredPrivilege))
        {
            denyReason = $"No {requiredPrivilege} privilege for path pattern: {pathPattern}";
            return false;
        }

        var patterns = _peerToPatterns.GetOrAdd(peerId, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        lock (patterns) patterns.Add(pathPattern);
        _logger?.LogDebug($"[ReplicaAccessControl] Peer {peerId} subscribed to {pathPattern}");
        return true;
    }

    public void Unsubscribe(string peerId, string pathPattern)
    {
        if (_peerToPatterns.TryGetValue(peerId, out var patterns))
        {
            lock (patterns) patterns.Remove(pathPattern);
        }
    }

    public void UnsubscribeAll(string peerId)
    {
        if (_peerToPatterns.TryRemove(peerId, out _))
            _logger?.LogDebug($"[ReplicaAccessControl] Unsubscribed all for peer: {peerId}");
    }

    public void ApplyImplicitSubscribe(string peerId)
    {
        if (!_hasSubscriptionConfig || !_registeredPeers.ContainsKey(peerId)) return;

        if (_subscriptionExcludeMode)
        {
            _peerToPatterns.GetOrAdd(peerId, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            return;
        }

        foreach (var path in _subscriptionPaths)
        {
            TrySubscribe(peerId, path, out _, "read");
        }
    }

    public bool HasPrivilege(string peerId, string replicaPath, string privilege)
    {
        var principal = Resolve(peerId);
        foreach (var rule in _authRules)
        {
            if (!PathMatches(replicaPath, rule.Path)) continue;

            if (rule.Blacklist.Contains(principal) || rule.Blacklist.Contains(peerId))
                return false;
            if (Granted(rule.Whitelist, principal, privilege) || Granted(rule.Whitelist, peerId, privilege))
                return true;
        }
        return !_hasAuthConfig;
    }

    private string Resolve(string peerId) =>
        _principals.TryGetValue(peerId, out var principal) && principal.Length > 0 ? principal : peerId;

    private static bool Granted(Dictionary<string, HashSet<string>> whitelist, string id, string privilege)
    {
        var key = id.Trim().ToLowerInvariant();
        if (whitelist.TryGetValue(key, out var privs) && privs.Contains(privilege))
            return true;
        return whitelist.TryGetValue("*", out privs) && privs.Contains(privilege);
    }

    public bool Exports(string path) =>
        ReplicaMount.Exports(_hasPublication ? _publicationPaths : null, path);

    public string PrincipalOf(string connectionId) => Resolve(connectionId);

    public string? Place(string localPrincipal, string remotePrincipal, string sourcePath) =>
        ReplicaMount.Place(_mounts, localPrincipal, remotePrincipal, sourcePath);

    public IReadOnlyList<string> MountRequests(string localPrincipal, string remotePrincipal) =>
        ReplicaMount.Requests(_mounts, localPrincipal, remotePrincipal);

    public string? SceneKeyFor(string localPrincipal, string owner, string sourcePath) =>
        ReplicaMount.Resolve(_mounts, localPrincipal, owner, sourcePath);

    public IReadOnlyList<string>? GetSubscribedPeers(string replicaPath)
    {
        if (_hasPublication && !Exports(replicaPath))
            return new List<string>();

        if (!_hasSubscriptionConfig)
            return null;

        if (_subscriptionExcludeMode)
        {
            foreach (var pattern in _subscriptionPaths)
            {
                if (PathMatches(replicaPath, pattern))
                    return new List<string>();
            }
            return _peerToPatterns.Keys.Where(peerId => HasPrivilege(peerId, replicaPath, "read")).ToList();
        }

        var result = new List<string>();
        foreach (var kvp in _peerToPatterns)
        {
            var peerId = kvp.Key;
            if (!HasPrivilege(peerId, replicaPath, "read"))
                continue;
            HashSet<string> patterns;
            lock (kvp.Value) patterns = new HashSet<string>(kvp.Value);
            foreach (var pattern in patterns)
            {
                if (PathMatches(replicaPath, pattern))
                {
                    result.Add(peerId);
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Path pattern matching: * = one segment, ** = zero or more segments.
    /// </summary>
    internal static bool PathMatches(string replicaPath, string pattern)
    {
        var pathParts = replicaPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var patternParts = pattern.Split('/', StringSplitOptions.RemoveEmptyEntries);

        int pi = 0, pp = 0;
        while (pp < patternParts.Length)
        {
            if (pi >= pathParts.Length)
                return patternParts[pp] == "**" && pp == patternParts.Length - 1;

            if (patternParts[pp] == "**")
                return true;

            if (patternParts[pp] == "*")
            {
                pi++;
                pp++;
                continue;
            }

            if (!string.Equals(patternParts[pp], pathParts[pi], StringComparison.OrdinalIgnoreCase))
                return false;

            pi++;
            pp++;
        }

        return pi >= pathParts.Length;
    }

    private static List<ReplicaMount.Mount> LoadMounts(IConfigNode cfg)
    {
        var mounts = new List<ReplicaMount.Mount>();
        if (!cfg.TryGetChildObject("subscription", out var subscription) || !subscription.HasKey("mounts"))
            return mounts;

        var destinations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in subscription.GetArray("mounts"))
        {
            var sourcePath = First(node, "sourcePath", "source-path");
            if (sourcePath.Length == 0)
                continue;
            var destination = First(node, "destinationPath", "destination-path");
            string? kept = null;
            if (destination.Length > 0)
            {
                if (!ReplicaMount.ValidDestination(destination) || !destinations.Add(destination))
                    continue;
                kept = destination;
            }
            var peer = First(node, "sourcePeer", "source-peer");
            mounts.Add(new ReplicaMount.Mount(peer.Length == 0 ? "*" : peer, sourcePath, kept));
        }
        return mounts;
    }

    private static string First(IConfigNode node, params string[] keys)
    {
        foreach (var key in keys)
        {
            var value = node.GetString(key).Trim();
            if (value.Length > 0)
                return value;
        }
        return "";
    }

    private sealed class AuthRule
    {
        public string Path { get; set; } = "";
        public Dictionary<string, HashSet<string>> Whitelist { get; set; } = new();
        public HashSet<string> Blacklist { get; set; } = new();
    }
}
