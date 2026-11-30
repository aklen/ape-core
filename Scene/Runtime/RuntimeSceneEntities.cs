using Ape.Core.Scene.Models;
using MessagePack;

namespace Ape.Core.Scene.Runtime;

/// <summary>Live ComponentGraph HSM projection. Local-only; never replicated.</summary>
[MessagePackObject(AllowPrivate = true)]
public sealed partial class GraphRuntimeEntity : Entity
{
    [IgnoreMember]
    private string _graphOwnerId = "";

    [IgnoreMember]
    private string _planName = "";

    [IgnoreMember]
    private string _currentState = "";

    [IgnoreMember]
    private string _hsmStatesJson = "[]";

    [IgnoreMember]
    private string _pendingEventsJson = "[]";

    [IgnoreMember]
    private string _treeJson = "{}";

    public GraphRuntimeEntity() : base(RuntimeSceneKeys.GraphTypeId)
    {
        DoNotReplicate = true;
    }

    [Key(210)]
    public string GraphOwnerId
    {
        get => _graphOwnerId;
        set => SetProperty(ref _graphOwnerId, value ?? "");
    }

    [Key(211)]
    public string PlanName
    {
        get => _planName;
        set => SetProperty(ref _planName, value ?? "");
    }

    [Key(212)]
    public string CurrentState
    {
        get => _currentState;
        set => SetProperty(ref _currentState, value ?? "");
    }

    [Key(213)]
    public string HsmStatesJson
    {
        get => _hsmStatesJson;
        set => SetProperty(ref _hsmStatesJson, value ?? "[]");
    }

    [Key(214)]
    public string PendingEventsJson
    {
        get => _pendingEventsJson;
        set => SetProperty(ref _pendingEventsJson, value ?? "[]");
    }

    /// <summary>Canonical hierarchical document (owner, HSM, nested stages).</summary>
    [Key(215)]
    public string TreeJson
    {
        get => _treeJson;
        set => SetProperty(ref _treeJson, value ?? "{}");
    }
}

/// <summary>Plugin lifecycle row under <c>system/diagnostics/runtime/plugins</c>.</summary>
[MessagePackObject(AllowPrivate = true)]
public sealed partial class PluginRuntimeEntity : Entity
{
    [IgnoreMember]
    private string _pluginKey = "";

    [IgnoreMember]
    private string _displayName = "";

    [IgnoreMember]
    private string _state = "";

    [IgnoreMember]
    private string _lastError = "";

    [IgnoreMember]
    private int _crashCount;

    [IgnoreMember]
    private bool _threadAlive;

    [IgnoreMember]
    private string _lastCrashUtc = "";

    public PluginRuntimeEntity() : base(RuntimeSceneKeys.PluginTypeId)
    {
        DoNotReplicate = true;
    }

    [Key(210)]
    public string PluginKey
    {
        get => _pluginKey;
        set => SetProperty(ref _pluginKey, value ?? "");
    }

    [Key(211)]
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value ?? "");
    }

    [Key(212)]
    public string State
    {
        get => _state;
        set => SetProperty(ref _state, value ?? "");
    }

    [Key(213)]
    public string LastError
    {
        get => _lastError;
        set => SetProperty(ref _lastError, value ?? "");
    }

    [Key(214)]
    public int CrashCount
    {
        get => _crashCount;
        set => SetProperty(ref _crashCount, value);
    }

    [Key(215)]
    public bool ThreadAlive
    {
        get => _threadAlive;
        set => SetProperty(ref _threadAlive, value);
    }

    [Key(216)]
    public string LastCrashUtc
    {
        get => _lastCrashUtc;
        set => SetProperty(ref _lastCrashUtc, value ?? "");
    }
}

/// <summary>Loaded service row under <c>system/diagnostics/runtime/services</c>.</summary>
[MessagePackObject(AllowPrivate = true)]
public sealed partial class ServiceRuntimeEntity : Entity
{
    [IgnoreMember]
    private string _serviceKey = "";

    [IgnoreMember]
    private string _displayName = "";

    [IgnoreMember]
    private string _kind = "";

    [IgnoreMember]
    private string _state = "";

    public ServiceRuntimeEntity() : base(RuntimeSceneKeys.ServiceTypeId)
    {
        DoNotReplicate = true;
    }

    [Key(210)]
    public string ServiceKey
    {
        get => _serviceKey;
        set => SetProperty(ref _serviceKey, value ?? "");
    }

    [Key(211)]
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value ?? "");
    }

    [Key(212)]
    public string Kind
    {
        get => _kind;
        set => SetProperty(ref _kind, value ?? "");
    }

    [Key(213)]
    public string State
    {
        get => _state;
        set => SetProperty(ref _state, value ?? "");
    }
}
