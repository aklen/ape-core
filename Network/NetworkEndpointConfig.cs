using Ape.Core.Config.Models;

namespace Ape.Core.Network;

/// <summary>
/// Reads static peer addresses and reconnect timing from an <c>Ape.Core.Network</c> section.
/// </summary>
public static class NetworkEndpointConfig
{
    public static readonly TimeSpan DefaultInitial = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan DefaultMax = TimeSpan.FromSeconds(8);

    /// <summary>Host plus an explicit port. A missing port is <see cref="UnresolvedHosts"/>, not the listen port.</summary>
    public static IReadOnlyList<(string Host, int Port)> Peers(IConfigNode? section) =>
        Read(section).Dials;

    /// <summary>Hosts whose port comes from discovery, or from the bound listen port when discovery connect is off.</summary>
    public static IReadOnlyList<string> UnresolvedHosts(IConfigNode? section) =>
        Read(section).Unresolved;

    /// <summary>Patterns (<c>10.8.0.*</c>, <c>10.8.0.0/24</c>) filled in by discovery.</summary>
    public static IReadOnlyList<string> Matches(IConfigNode? section) =>
        Read(section).Matches;

    /// <summary>Match patterns plus unresolved hosts. Discovery uses this to decide which advertisements to dial.</summary>
    public static IReadOnlyList<string> DialPatterns(IConfigNode? section)
    {
        var read = Read(section);
        if (read.Matches.Count == 0)
            return read.Unresolved;
        if (read.Unresolved.Count == 0)
            return read.Matches;
        return read.Matches.Concat(read.Unresolved).ToArray();
    }

    /// <summary>
    /// Present <c>accept</c> list, including an empty one. A missing key returns null, which allows every inbound socket.
    /// </summary>
    public static IReadOnlyList<string>? Accept(IConfigNode? section)
    {
        if (section == null || !section.HasKey("accept"))
            return null;
        return section.GetStringArray("accept");
    }

    private static (IReadOnlyList<(string Host, int Port)> Dials, IReadOnlyList<string> Unresolved, IReadOnlyList<string> Matches) Read(IConfigNode? section)
    {
        var dials = new List<(string Host, int Port)>();
        var unresolved = new List<string>();
        var matches = new List<string>();
        if (section == null || !section.HasKey("peers"))
            return (dials, unresolved, matches);

        foreach (var peer in section.GetArray("peers"))
        {
            var pattern = peer.GetString("match").Trim();
            if (pattern.Length > 0)
            {
                matches.Add(pattern);
                continue;
            }

            var host = peer.GetString("host").Trim();
            if (host.Length == 0)
                continue;
            if (!peer.HasKey("port"))
            {
                unresolved.Add(host);
                continue;
            }

            var port = peer.GetInt("port");
            if (port is > 0 and <= 65535)
                dials.Add((host, port));
        }

        return (dials, unresolved, matches);
    }

    public static (TimeSpan Initial, TimeSpan Max) Reconnect(IConfigNode? section)
    {
        if (section == null || !section.TryGetChildObject("reconnect", out var reconnect))
            return (DefaultInitial, DefaultMax);

        var initialSeconds = reconnect.GetInt("initialSeconds", (int)DefaultInitial.TotalSeconds);
        var maxSeconds = reconnect.GetInt("maxSeconds", (int)DefaultMax.TotalSeconds);
        if (initialSeconds <= 0)
            initialSeconds = (int)DefaultInitial.TotalSeconds;
        if (maxSeconds < initialSeconds)
            maxSeconds = initialSeconds;

        return (TimeSpan.FromSeconds(initialSeconds), TimeSpan.FromSeconds(maxSeconds));
    }
}
