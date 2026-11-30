using Ape.Core.Graph;
using Ape.Core.Runtime.Plugin;
using Ape.Core.Runtime.Plugin.Models;
using Ape.Core.Runtime.Plugin.Services;
using Ape.Core.Runtime.Service;
using Ape.Core.Scene.Commit;
using Microsoft.Extensions.DependencyInjection;

namespace Ape.Core.Scene.Runtime;

/// <summary>
/// Core diagnostics: graph hub, runtime entity factories, and the late-frame scene publisher.
/// Always loaded. The <see cref="RuntimeSceneKeys.Root"/> tree is local-only.
/// </summary>
public sealed class RuntimeDiagnosticsService : ICoreService, IPluginStatusSource, IServiceStatusSource
{
    private readonly GraphRuntimeHub _hub = new();
    private readonly object _gate = new();
    private PluginManager? _plugins;
    private IReadOnlyList<RuntimeServiceStatus> _services = [];

    public string ServiceId => "core-runtime-diagnostics";

    public string Name => "Runtime diagnostics";

    public void Register(IServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton(this);
        serviceCollection.AddSingleton<IGraphRuntimeHub>(_hub);
        serviceCollection.AddSingleton<IPluginStatusSource>(this);
        serviceCollection.AddSingleton<IServiceStatusSource>(this);
    }

    public void Initialize(IServiceProvider services)
    {
        GraphRuntimeHub.Current = _hub;
        var registry = services.GetRequiredService<ISceneEntityRegistry>();
        registry.Register(RuntimeSceneKeys.GraphTypeId, static (_, id, _) => new GraphRuntimeEntity { Id = id });
        registry.Register(RuntimeSceneKeys.PluginTypeId, static (_, id, _) => new PluginRuntimeEntity { Id = id });
        registry.Register(RuntimeSceneKeys.ServiceTypeId, static (_, id, _) => new ServiceRuntimeEntity { Id = id });

        var publisher = new RuntimeScenePublisher(
            _hub,
            this,
            this,
            services.GetRequiredService<ISceneRead>());
        services.GetRequiredService<IFrameParticipantRegistry>().Register(publisher);
    }

    public void Start(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _services = _services
                .Select(s => new RuntimeServiceStatus
                {
                    ServiceId = s.ServiceId,
                    Name = s.Name,
                    Kind = s.Kind,
                    State = "Running",
                })
                .ToArray();
        }
    }

    public void Stop()
    {
        if (ReferenceEquals(GraphRuntimeHub.Current, _hub))
            GraphRuntimeHub.Current = null;
        _hub.Clear();
        lock (_gate)
            _plugins = null;
    }

    /// <summary>Called by the host after the bootstrap list is known, before <see cref="Start"/>.</summary>
    public void BindServices(IReadOnlyList<IService> bootstrap)
    {
        ArgumentNullException.ThrowIfNull(bootstrap);
        var rows = new RuntimeServiceStatus[bootstrap.Count];
        for (var i = 0; i < bootstrap.Count; i++)
        {
            var service = bootstrap[i];
            rows[i] = new RuntimeServiceStatus
            {
                ServiceId = service.ServiceId,
                Name = service.Name,
                Kind = service is ICoreService ? "core" : "pluggable",
                State = "Registered",
            };
        }

        lock (_gate)
            _services = rows;
    }

    /// <summary>Called by the host after <see cref="PluginManager"/> is constructed.</summary>
    public void BindPlugins(PluginManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);
        lock (_gate)
            _plugins = manager;
    }

    public IReadOnlyList<PluginStatus> GetPluginStatuses()
    {
        lock (_gate)
            return _plugins?.GetPluginStatuses() ?? [];
    }

    public IReadOnlyList<RuntimeServiceStatus> GetServiceStatuses()
    {
        lock (_gate)
            return _services;
    }
}
