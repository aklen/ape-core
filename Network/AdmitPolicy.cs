using System.Net;
using System.Net.Sockets;

namespace Ape.Core.Network;

/// <summary>
/// Which connection survives when a second handshake to the same principal finishes.
/// </summary>
public enum SessionChoice
{
    /// <summary>This handshake becomes the session. The other direction closes.</summary>
    KeepNew,

    /// <summary>The session already held is the one the tie-break wants.</summary>
    KeepExisting
}

/// <summary>
/// One live session per principal. When both directions exist, the greater id is the dialer.
/// A lone session is kept, so a one-way dial still connects.
/// </summary>
public static class SessionChoiceRules
{
    public static SessionChoice Choose(bool? existingOutbound, bool thisOutbound, string? localId, string? remoteId)
    {
        if (existingOutbound is null)
            return SessionChoice.KeepNew;

        var weDial = Opens(localId, remoteId);
        var thisWins = thisOutbound == weDial;
        var existingWins = existingOutbound.Value == weDial;
        return thisWins && !existingWins ? SessionChoice.KeepNew : SessionChoice.KeepExisting;
    }

    /// <summary>The greater id opens the session. Both peers compute the same answer.</summary>
    public static bool Opens(string? localId, string? remoteId) =>
        !string.IsNullOrEmpty(localId)
        && !string.IsNullOrEmpty(remoteId)
        && string.CompareOrdinal(localId, remoteId) > 0;

    /// <summary><c>uuid:{id}::urn</c> yields <c>id</c>. Anything else is compared as written.</summary>
    public static string PeerKey(string? usn)
    {
        if (string.IsNullOrEmpty(usn))
            return "";

        const string prefix = "uuid:";
        if (!usn.StartsWith(prefix, StringComparison.Ordinal))
            return usn;

        var rest = usn.AsSpan(prefix.Length);
        var split = rest.IndexOf("::".AsSpan(), StringComparison.Ordinal);
        var id = (split >= 0 ? rest[..split] : rest).Trim();
        return id.Length == 0 ? "" : id.ToString();
    }
}

/// <summary>
/// Inbound gate. A missing socket list allows every address. An empty socket list allows none.
/// <c>principal:</c> rules are checked after the handshake.
/// </summary>
public sealed class AdmitPolicy
{
    private readonly List<SocketRule>? _sockets;
    private readonly List<string> _principals;

    private AdmitPolicy(List<SocketRule>? sockets, List<string> principals)
    {
        _sockets = sockets;
        _principals = principals;
    }

    public static AdmitPolicy AllowAll() => new(null, []);

    /// <summary>
    /// <c>accept</c> entries. An empty list denies every inbound socket.
    /// </summary>
    public static AdmitPolicy From(IReadOnlyList<string> rules)
    {
        var sockets = new List<SocketRule>();
        var principals = new List<string>();
        foreach (var raw in rules)
        {
            var rule = raw.Trim();
            if (rule.Length == 0)
                continue;
            if (PrincipalId(rule) is { } id)
            {
                principals.Add(id);
                continue;
            }

            if (TryParseSocket(rule, out var socket))
                sockets.Add(socket);
        }

        List<SocketRule>? socketList = sockets.Count == 0
            ? principals.Count == 0 ? [] : null
            : sockets;
        return new AdmitPolicy(socketList, principals);
    }

    public bool AllowsSocket(EndPoint? endpoint)
    {
        if (endpoint is not IPEndPoint ip)
            return _sockets is null;
        return Allows(ip.Address, ip.Port);
    }

    public bool Allows(IPAddress address, int port)
    {
        if (_sockets is null)
            return true;
        foreach (var rule in _sockets)
        {
            if (rule.Matches(address, port))
                return true;
        }

        return false;
    }

    public bool AllowsPrincipal(string? id)
    {
        if (_principals.Count == 0)
            return true;
        if (string.IsNullOrEmpty(id))
            return false;
        var key = id.Trim().ToLowerInvariant();
        foreach (var rule in _principals)
        {
            if (string.Equals(rule, key, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>True when one dial pattern selects this endpoint. Principal rules do not.</summary>
    public static bool MatchesAny(IReadOnlyList<string> rules, IPAddress address, int port)
    {
        foreach (var raw in rules)
        {
            if (TryParseSocket(raw.Trim(), out var rule) && rule.Matches(address, port))
                return true;
        }

        return false;
    }

    private static string? PrincipalId(string rule)
    {
        const string prefix = "principal:";
        if (rule.Length < prefix.Length || !rule.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var rest = rule[prefix.Length..].Trim();
        return rest.Length == 0 ? null : rest.ToLowerInvariant();
    }

    private static bool TryParseSocket(string rule, out SocketRule parsed)
    {
        parsed = default;
        if (rule.Length == 0)
            return false;

        if (rule.Contains('/') && !rule.Contains('*'))
        {
            var slash = rule.IndexOf('/');
            if (!IPAddress.TryParse(rule[..slash].Trim(), out var network))
                return false;
            if (!int.TryParse(rule[(slash + 1)..].Trim(), out var prefix) || prefix is < 0 or > 32)
                return false;
            parsed = new SocketRule(SocketKind.Cidr, network, prefix, null, null);
            return true;
        }

        SplitPort(rule, out var host, out var port);
        if (host.Contains('*'))
        {
            parsed = new SocketRule(SocketKind.Glob, null, 0, host, port);
            return true;
        }

        if (!IPAddress.TryParse(host, out var address))
            return false;
        parsed = new SocketRule(SocketKind.Ip, address, 0, null, port);
        return true;
    }

    private static void SplitPort(string rule, out string host, out int? port)
    {
        host = rule;
        port = null;
        var split = rule.LastIndexOf(':');
        if (split <= 0)
            return;
        var maybeHost = rule[..split];
        if (maybeHost.Contains(':'))
            return;
        if (int.TryParse(rule[(split + 1)..], out var value) && value is > 0 and <= 65535)
        {
            host = maybeHost;
            port = value;
        }
    }

    private readonly record struct SocketRule(SocketKind Kind, IPAddress? Address, int Prefix, string? Host, int? Port)
    {
        public bool Matches(IPAddress address, int port) => Kind switch
        {
            SocketKind.Ip => Address!.Equals(address) && (Port is null || Port == port),
            SocketKind.Cidr => CidrContains(Address!, Prefix, address),
            SocketKind.Glob => (Port is null || Port == port) && SegmentsMatch(address.ToString(), Host!),
            _ => false
        };
    }

    private enum SocketKind
    {
        Ip,
        Cidr,
        Glob
    }

    private static bool CidrContains(IPAddress network, int prefix, IPAddress ip)
    {
        if (network.AddressFamily != AddressFamily.InterNetwork || ip.AddressFamily != AddressFamily.InterNetwork)
            return false;
        if (prefix == 0)
            return true;
        var mask = prefix == 32 ? uint.MaxValue : uint.MaxValue << (32 - prefix);
        return (ToUInt32(network) & mask) == (ToUInt32(ip) & mask);
    }

    private static uint ToUInt32(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }

    private static bool SegmentsMatch(string text, string pattern)
    {
        var left = text.Split('.');
        var right = pattern.Split('.');
        if (left.Length != right.Length)
            return false;
        for (var i = 0; i < left.Length; i++)
        {
            if (right[i] != "*" && !string.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }
}
