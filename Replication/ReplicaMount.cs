using Ape.Core.Replication.Services;

namespace Ape.Core.Replication;

/// <summary>
/// Publication is what a peer exports. A subscription mount is where the receiver puts it.
/// The destination stays on the receiver. The packet still carries the source path.
/// </summary>
public static class ReplicaMount
{
    public readonly record struct Mount(string SourcePeer, string SourcePath, string? Destination);

    /// <summary>
    /// <paramref name="publication"/> null means the key is absent and every path may leave.
    /// An empty list exports nothing.
    /// </summary>
    public static bool Exports(IReadOnlyList<string>? publication, string path)
    {
        if (publication == null)
            return true;
        foreach (var pattern in publication)
        {
            if (ReplicaAccessControlService.PathMatches(path, pattern))
                return true;
        }
        return false;
    }

    public static string? Place(
        IReadOnlyList<Mount> mounts,
        string localPrincipal,
        string remotePrincipal,
        string sourcePath)
    {
        if (mounts.Count == 0)
            return sourcePath;
        if (string.IsNullOrEmpty(remotePrincipal)
            || string.Equals(remotePrincipal, localPrincipal, StringComparison.OrdinalIgnoreCase))
            return null;

        foreach (var mount in mounts)
        {
            if (!PrincipalMatches(mount.SourcePeer, remotePrincipal)
                || !ReplicaAccessControlService.PathMatches(sourcePath, mount.SourcePath))
                continue;
            return mount.Destination == null
                ? OwnerNamespace(remotePrincipal, sourcePath)
                : RewriteSelf(mount.Destination, localPrincipal);
        }
        return null;
    }

    public static List<string> Requests(
        IReadOnlyList<Mount> mounts,
        string localPrincipal,
        string remotePrincipal)
    {
        var paths = new List<string>();
        if (string.IsNullOrEmpty(remotePrincipal)
            || string.Equals(remotePrincipal, localPrincipal, StringComparison.OrdinalIgnoreCase))
            return paths;
        foreach (var mount in mounts)
        {
            if (PrincipalMatches(mount.SourcePeer, remotePrincipal) && !paths.Contains(mount.SourcePath))
                paths.Add(mount.SourcePath);
        }
        return paths;
    }

    /// <summary>
    /// Scene key for an owner's source path.
    /// <c>self</c> and <c>local</c> are the local principal and keep the source path.
    /// A remote owner uses the subscription mount. Null means this peer does not place that path.
    /// </summary>
    public static string? Resolve(
        IReadOnlyList<Mount> mounts,
        string localPrincipal,
        string owner,
        string sourcePath)
    {
        owner = owner.Trim();
        if (owner.Length == 0 || string.IsNullOrEmpty(sourcePath))
            return null;
        var ownerName = owner.Trim('/');
        var local = localPrincipal.Trim().Trim('/');
        if (ownerName.Equals("self", StringComparison.OrdinalIgnoreCase)
            || ownerName.Equals("local", StringComparison.OrdinalIgnoreCase)
            || (local.Length > 0 && ownerName.Equals(local, StringComparison.OrdinalIgnoreCase)))
            return sourcePath;
        return Place(mounts, localPrincipal, owner, sourcePath);
    }

    public static bool ValidDestination(string destination) =>
        destination == "/self" || destination.StartsWith("/self/", StringComparison.Ordinal);

    private static string RewriteSelf(string destination, string localPrincipal)
    {
        var local = localPrincipal.Trim().Trim('/');
        if (destination == "/self")
            return "/" + local;
        return "/" + local + destination["/self".Length..];
    }

    private static string OwnerNamespace(string remotePrincipal, string sourcePath)
    {
        var remote = remotePrincipal.Trim().Trim('/');
        var source = sourcePath.StartsWith('/') ? sourcePath : "/" + sourcePath;
        return "/" + remote + source;
    }

    private static bool PrincipalMatches(string pattern, string principal)
    {
        pattern = pattern.Trim();
        if (pattern.Length == 0 || pattern == "*")
            return true;
        if (!pattern.Contains('*'))
            return string.Equals(pattern, principal, StringComparison.OrdinalIgnoreCase);

        var principalLower = principal.ToLowerInvariant();
        var parts = pattern.Split('*');
        var rest = principalLower;
        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            if (part.Length == 0)
                continue;
            part = part.ToLowerInvariant();
            var found = rest.IndexOf(part, StringComparison.Ordinal);
            if (found < 0)
                return false;
            if (index == 0 && !pattern.StartsWith('*') && found != 0)
                return false;
            rest = rest[(found + part.Length)..];
        }
        return pattern.EndsWith('*') || rest.Length == 0;
    }
}
