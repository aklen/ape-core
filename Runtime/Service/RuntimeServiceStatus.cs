namespace Ape.Core.Runtime.Service;

/// <summary>One loaded Core or module service for the <c>system/diagnostics/runtime/services</c> projection.</summary>
public sealed class RuntimeServiceStatus
{
    public required string ServiceId { get; init; }

    public required string Name { get; init; }

    /// <summary><c>core</c> or <c>pluggable</c>.</summary>
    public required string Kind { get; init; }

    public required string State { get; init; }
}

/// <summary>Catalog of services the host actually constructed.</summary>
public interface IServiceStatusSource
{
    IReadOnlyList<RuntimeServiceStatus> GetServiceStatuses();
}
