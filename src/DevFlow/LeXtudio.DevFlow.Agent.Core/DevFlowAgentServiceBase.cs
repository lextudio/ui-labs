using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Maui.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core.Css;
using Microsoft.Maui.DevFlow.Agent.Core.Network;

namespace LeXtudio.DevFlow.Agent.Core;

public abstract partial class DevFlowAgentServiceBase : DevFlowAgentService
{
    private bool _started;

    static DevFlowAgentServiceBase()
    {
        // Request bodies are private nested types, so no other assembly can generate metadata for them. Registering
        // the context lets BodyAs<T> work with JSON reflection disabled (NativeAOT, trimming).
        AgentJson.RegisterContext(new RequestJsonContext(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }));
    }

    [JsonSerializable(typeof(AlertDismissRequest))]
    [JsonSerializable(typeof(AssertRequest))]
    [JsonSerializable(typeof(MoveRequest))]
    [JsonSerializable(typeof(ClickRequest))]
    [JsonSerializable(typeof(TapRequest))]
    [JsonSerializable(typeof(ScrollRequest))]
    [JsonSerializable(typeof(FillRequest))]
    [JsonSerializable(typeof(DragRequest))]
    [JsonSerializable(typeof(ActionRequest))]
    [JsonSerializable(typeof(KeyRequest))]
    [JsonSerializable(typeof(InputSourceRequest))]
    [JsonSerializable(typeof(WebViewCdpRequest))]
    [JsonSerializable(typeof(BatchRequest))]
    [JsonSerializable(typeof(ThemeSetRequest))]
    [JsonSerializable(typeof(InvokeActionRequest))]
    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    private sealed partial class RequestJsonContext : JsonSerializerContext;

    // Actions are discovered by reflecting over AppDomain.CurrentDomain.GetAssemblies(), but many
    // hosts (e.g. SharpDevelop's addin tree) load assemblies lazily well after startup - the first
    // ever action invocation used to permanently cache the discovery result via a Lazy<T>, so any
    // action whose declaring assembly loaded after that first call was never found for the rest of
    // the process's lifetime. Looking again when the assembly count changes keeps the common case
    // (nothing new loaded) as cheap as the old cache while staying correct as addins load.
    //
    // Looking again must not mean reflecting over everything again: a host that loads assemblies
    // lazily changes that count on nearly every call for minutes after startup, and one full pass
    // over a large application allocated about 20 MB of reflection objects that the runtime then
    // keeps. So an assembly is examined once (_examinedActionAssemblies), and its types are read
    // only if it can declare an action at all (MayDeclareActions).
    private readonly object _actionDiscoveryGate = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Assembly, object> _examinedActionAssemblies = new();
    private readonly List<InvokeActionEntry> _discoveredActions = new();
    private readonly HashSet<string> _discoveredActionNames = new(StringComparer.OrdinalIgnoreCase);
    private InvokeActionEntry[] _cachedActionDefinitions = Array.Empty<InvokeActionEntry>();
    private int _cachedAssemblyCount = -1;
    private int _actionAssemblyTypeScans;

    protected DevFlowAgentServiceBase(AgentOptions? options = null)
        : base(options)
    {
        Options = options ?? new AgentOptions();

        // Upstream registers the shared contract in its own constructor. Re-registering the same paths
        // here overwrites those entries, because AgentHttpServer.Map* assigns into a dictionary, so the
        // LeXtudio handlers keep their existing behavior while every route upstream adds beyond this set
        // stays available. Routes upstream declares as protected or private (network, invoke, theme,
        // webview) are replaced the same way rather than overridden.
        RegisterRoutes();
    }

    protected AgentOptions Options { get; }

    /// <summary>
    /// Starts the HTTP server. Upstream exposes only <c>StartServerOnly</c>, so this keeps the
    /// parameterless entry point the desktop agents and their tests already call.
    /// </summary>
    public void Start()
    {
        if (_started) return;
        StartServerOnly(_dispatcher);
        _started = true;
    }

    protected abstract string AgentId { get; }
    protected abstract string AgentName { get; }
    protected abstract override string FrameworkName { get; }

    /// <summary>
    /// Reports the UI framework this agent actually drives.
    /// </summary>
    /// <remarks>
    /// Upstream defaults this to the host operating system (<c>appkit</c> on macOS, <c>winui</c> on
    /// Windows), which mislabelled the desktop agents: the LibreWinForms agent on macOS described itself
    /// as the <c>appkit</c> backend, and a WinForms agent on Windows would claim <c>winui</c>. The value
    /// also surfaces in the reason text clients receive for an unavailable capability
    /// ("Not supported by the '...' DevFlow backend"), so the mismatch was visible to anyone reading a
    /// <c>not_supported</c> response. <see cref="FrameworkName"/> is already correct per agent, so reuse it.
    /// </remarks>
    protected override string UiFrameworkName => FrameworkName;
    protected abstract Task<List<ElementInfo>> BuildTreeAsync();
    protected abstract Task<ElementInfo?> FindElementAsync(string id);
    protected abstract Task<List<ElementInfo>> QueryElementsAsync(string? type = null, string? automationId = null, string? text = null, int maxResults = 50, int maxDepth = 24);
    protected abstract Task<byte[]?> CaptureScreenshotAsync(string? elementId = null, string? selector = null);
    protected virtual Task<object?> GetWebViewContextsAsync() => Task.FromResult<object?>(new Dictionary<string, object?> { ["contexts"] = new List<object>() });
    protected virtual Task<byte[]?> CaptureWebViewScreenshotAsync(string? contextId = null) => Task.FromResult<byte[]?>(null);
    protected virtual Task<object?> SendWebViewCdpCommandAsync(string? contextId, string method, JsonElement? @params) => Task.FromResult<object?>(null);
    protected abstract Task<bool> TryTapAsync(string elementId);
    protected abstract Task<bool> TryScrollAsync(string elementId, double deltaX, double deltaY);
    protected abstract Task<bool> TryFillAsync(string elementId, string text);
    protected abstract Task<bool> TryClearAsync(string elementId);
    protected abstract Task<bool> TryFocusAsync(string elementId);
    protected abstract Task<object?> TryKeyAsync(string? elementId, string? key, string? text);
    protected abstract Task<bool> TryBackAsync();
    protected abstract Task<object?> GetThemeAsync();
    protected abstract Task<object?> SetThemeAsync(string theme);
    protected abstract Task<string?> GetApplicationNameAsync();
    protected virtual async Task<object?> TryTapResponseAsync(string elementId)
        => await TryTapAsync(elementId).ConfigureAwait(false) ? CreateSuccessResult() : null;
    protected virtual async Task<object?> TryScrollResponseAsync(string elementId, double deltaX, double deltaY)
        => await TryScrollAsync(elementId, deltaX, deltaY).ConfigureAwait(false) ? CreateSuccessResult(elementId: elementId, deltaX: deltaX, deltaY: deltaY) : null;
    protected virtual async Task<object?> TryFillResponseAsync(string elementId, string text)
        => await TryFillAsync(elementId, text).ConfigureAwait(false) ? CreateSuccessResult(elementId: elementId, text: text) : null;
    protected virtual async Task<object?> TryClearResponseAsync(string elementId)
        => await TryClearAsync(elementId).ConfigureAwait(false) ? CreateSuccessResult(elementId: elementId, text: string.Empty) : null;
    protected virtual async Task<object?> TryFocusResponseAsync(string elementId)
        => await TryFocusAsync(elementId).ConfigureAwait(false) ? CreateSuccessResult(elementId: elementId) : null;
    protected virtual async Task<object?> TryBackResponseAsync()
        => await TryBackAsync().ConfigureAwait(false) ? CreateSuccessResult() : null;
    // Drag is opt-in per agent (needs OS-level pointer injection). Default: unsupported.
    protected virtual Task<object?> TryDragResponseAsync(DragRequest request)
        => Task.FromResult<object?>(null);
    protected virtual object GetCapabilities() => new Dictionary<string, object?>
    {
        ["screenshots"] = true,
        ["elementScreenshots"] = true,
        ["selectorScreenshots"] = true,
        ["tap"] = true,
        ["scroll"] = true,
        ["structuredErrors"] = true,
        ["webview"] = false,
        ["webviewCdp"] = false,
        ["multiWindow"] = false,
    };

    protected static ActionSimulationResult CreateSuccessResult(
        string? simulationMode = null,
        string? elementId = null,
        string? key = null,
        string? text = null,
        double? deltaX = null,
        double? deltaY = null)
        => new()
        {
            Success = true,
            SimulationMode = simulationMode,
            ElementId = elementId,
            Key = key,
            Text = text,
            DeltaX = deltaX,
            DeltaY = deltaY
        };

    private new void RegisterRoutes()
    {
        _server.MapGet("/api/v1/agent/status", HandleStatusAsync);
        _server.MapGet("/api/v1/ui/tree", HandleTreeAsync);
        _server.MapGet("/api/v1/ui/elements/{id}", HandleElementAsync);
        _server.MapGet("/api/v1/ui/elements", HandleQueryAsync);
        _server.MapGet("/api/v1/ui/screenshot", HandleScreenshotAsync);
        _server.MapGet("/api/v1/webview/contexts", HandleWebViewContextsAsync);
        _server.MapGet("/api/v1/webview/screenshot", HandleWebViewScreenshotAsync);
        _server.MapPost("/api/v1/webview/cdp", HandleWebViewCdpAsync);
        _server.MapPost("/api/v1/ui/actions/tap", HandleTapAsync);
        _server.MapPost("/api/v1/ui/actions/right-tap", HandleRightTapAsync);
        _server.MapPost("/api/v1/ui/actions/fill", HandleFillAsync);
        _server.MapPost("/api/v1/ui/actions/clear", HandleClearAsync);
        _server.MapPost("/api/v1/ui/actions/focus", HandleFocusAsync);
        _server.MapPost("/api/v1/ui/actions/key", HandleKeyAsync);
        _server.MapPost("/api/v1/ui/actions/back", HandleBackAsync);
        _server.MapPost("/api/v1/ui/actions/batch", HandleBatchAsync);
        _server.MapPost("/api/v1/ui/actions/scroll", HandleScrollAsync);
        _server.MapPost("/api/v1/ui/actions/drag", HandleDragAsync);
        _server.MapPost("/api/v1/ui/actions/move", HandleMoveAsync);
        _server.MapPost("/api/v1/ui/actions/click", HandleClickAsync);
        _server.MapPost("/api/v1/ui/actions/press", HandlePressAsync);
        _server.MapPost("/api/v1/ui/actions/drag-move", HandleDragMoveAsync);
        _server.MapPost("/api/v1/ui/actions/release", HandleReleaseAsync);
        _server.MapPost("/api/v1/ui/actions/keydown", HandleKeyDownAsync);
        _server.MapPost("/api/v1/ui/actions/keyup", HandleKeyUpAsync);
        _server.MapGet("/api/v1/ui/input-source", HandleInputSourceAsync);
        _server.MapPost("/api/v1/ui/input-source", HandleSelectInputSourceAsync);
        _server.MapGet("/api/v1/device/app/theme", HandleThemeGetAsync);
        _server.MapPut("/api/v1/device/app/theme", HandleThemeSetAsync);
        _server.MapGet("/api/v1/invoke/actions", HandleListInvokeActionsAsync);
        _server.MapPost("/api/v1/invoke/actions/{name}", HandleInvokeActionAsync);
        _server.MapGet("/api/v1/network/requests", HandleNetworkListAsync);
        _server.MapGet("/api/v1/network/requests/{id}", HandleNetworkDetailAsync);
        _server.MapDelete("/api/v1/network/requests", HandleNetworkClearAsync);
        _server.MapGet("/api/v1/ui/query-selector", HandleQuerySelectorAsync);
        _server.MapGet("/api/v1/ui/hit-test", HandleHitTestAsync);
        _server.MapPost("/api/v1/ui/assert", HandleAssertAsync);
        _server.MapGet("/api/v1/alert/detect", HandleAlertDetectAsync);
        _server.MapPost("/api/v1/alert/dismiss", HandleAlertDismissAsync);
    }

    private Task<HttpResponse> HandleAlertDetectAsync(HttpRequest request)
    {
        var alert = WindowsAlertDetector.Detect();
        return Task.FromResult(alert != null
            ? DevFlowJson.Json(new Dictionary<string, object?> { ["present"] = true, ["message"] = alert.Message, ["buttons"] = alert.Buttons.Select(b => b.Text).ToList() })
            : DevFlowJson.Json(new Dictionary<string, object?> { ["present"] = false }));
    }

    private Task<HttpResponse> HandleAlertDismissAsync(HttpRequest request)
    {
        var body = request.BodyAs<AlertDismissRequest>();
        var dismissed = WindowsAlertDetector.Dismiss(body?.ButtonLabel);
        return Task.FromResult(dismissed
            ? DevFlowJson.Json(new Dictionary<string, object?> { ["success"] = true })
            : HttpResponse.Error("No alert dialog detected to dismiss.", 404));
    }

    private sealed class AlertDismissRequest
    {
        public string? ButtonLabel { get; set; }
    }

    private async Task<HttpResponse> HandleQuerySelectorAsync(HttpRequest request)
    {
        if (!request.QueryParams.TryGetValue("selector", out var selector) || string.IsNullOrWhiteSpace(selector))
            return HttpResponse.Error("Missing required query parameter 'selector'", 400);

        var tree = await BuildTreeAsync().ConfigureAwait(false);
        try
        {
            var results = CssSelectorEngine.Query(tree, selector);
            return DevFlowJson.Json(new Dictionary<string, object?> { ["elements"] = results, ["count"] = results.Count });
        }
        catch (Exception ex)
        {
            return HttpResponse.Error($"Invalid selector: {ex.Message}", 400);
        }
    }

    private async Task<HttpResponse> HandleHitTestAsync(HttpRequest request)
    {
        if (!request.QueryParams.TryGetValue("x", out var xRaw) || !double.TryParse(xRaw, out var x) ||
            !request.QueryParams.TryGetValue("y", out var yRaw) || !double.TryParse(yRaw, out var y))
            return HttpResponse.Error("Missing or invalid required query parameters 'x' and 'y'", 400);

        var tree = await BuildTreeAsync().ConfigureAwait(false);
        var hits = new List<ElementInfo>();
        foreach (var root in tree)
            CollectHits(root, x, y, hits);

        // Deepest match last; report topmost-most-specific first.
        hits.Reverse();
        return DevFlowJson.Json(new Dictionary<string, object?> { ["elements"] = hits, ["topmost"] = hits.FirstOrDefault() });
    }

    private static void CollectHits(ElementInfo element, double x, double y, List<ElementInfo> hits)
    {
        var bounds = element.Bounds;
        if (bounds != null && x >= bounds.X && x <= bounds.X + bounds.Width && y >= bounds.Y && y <= bounds.Y + bounds.Height)
            hits.Add(StripChildren(element));

        if (element.Children == null)
            return;

        foreach (var child in element.Children)
            CollectHits(child, x, y, hits);
    }

    // Hit-test results must not carry each ancestor's full nested subtree — without
    // stripping, every matched ancestor re-embeds the remainder of the tree it
    // contains, so a hit near the tree root can multiply the response size by the
    // number of ancestors matched.
    private static ElementInfo StripChildren(ElementInfo el) => new()
    {
        Id = el.Id,
        ParentId = el.ParentId,
        Type = el.Type,
        FullType = el.FullType,
        AutomationId = el.AutomationId,
        Text = el.Text,
        Value = el.Value,
        IsVisible = el.IsVisible,
        IsEnabled = el.IsEnabled,
        IsFocused = el.IsFocused,
        Opacity = el.Opacity,
        Bounds = el.Bounds,
        Gestures = el.Gestures,
        StyleClass = el.StyleClass,
        NativeType = el.NativeType,
        NativeProperties = el.NativeProperties,
        Children = null,
    };

    private async Task<HttpResponse> HandleAssertAsync(HttpRequest request)
    {
        var body = request.BodyAs<AssertRequest>();
        if (body == null || string.IsNullOrWhiteSpace(body.Selector))
            return HttpResponse.Error("Missing required field 'selector'", 400);

        var tree = await BuildTreeAsync().ConfigureAwait(false);
        List<ElementInfo> matches;
        try
        {
            matches = CssSelectorEngine.Query(tree, body.Selector);
        }
        catch (Exception ex)
        {
            return HttpResponse.Error($"Invalid selector: {ex.Message}", 400);
        }

        var failures = new List<string>();

        if (body.Exists is bool expectedExists && expectedExists != matches.Count > 0)
            failures.Add($"expected exists={expectedExists} but matched {matches.Count} element(s)");

        if (body.Count is int expectedCount && matches.Count != expectedCount)
            failures.Add($"expected count={expectedCount} but matched {matches.Count} element(s)");

        if (body.TextEquals != null && !matches.Any(m => string.Equals(m.Text, body.TextEquals, StringComparison.Ordinal)))
            failures.Add($"expected an element with text=='{body.TextEquals}'");

        if (body.TextContains != null && !matches.Any(m => m.Text != null && m.Text.Contains(body.TextContains, StringComparison.Ordinal)))
            failures.Add($"expected an element with text containing '{body.TextContains}'");

        return DevFlowJson.Json(new Dictionary<string, object?>
        {
            ["success"] = failures.Count == 0,
            ["selector"] = body.Selector,
            ["matchCount"] = matches.Count,
            ["failures"] = failures,
        });
    }

    private sealed class AssertRequest
    {
        public string? Selector { get; set; }
        public bool? Exists { get; set; }
        public int? Count { get; set; }
        public string? TextEquals { get; set; }
        public string? TextContains { get; set; }
    }

    private Task<HttpResponse> HandleNetworkListAsync(HttpRequest request)
    {
        var count = 100;
        if (request.QueryParams.TryGetValue("count", out var countValue) && int.TryParse(countValue, out var parsedCount))
            count = parsedCount;

        request.QueryParams.TryGetValue("host", out var host);
        request.QueryParams.TryGetValue("method", out var method);
        int? status = request.QueryParams.TryGetValue("status", out var statusValue) && int.TryParse(statusValue, out var parsedStatus)
            ? parsedStatus
            : null;

        var entries = NetworkStore.GetRecent(count, host, method, status).Select(e => e.ToSummary());
        return Task.FromResult(DevFlowJson.Json(new Dictionary<string, object?> { ["requests"] = entries.ToList(), ["total"] = NetworkStore.Count }));
    }

    private Task<HttpResponse> HandleNetworkDetailAsync(HttpRequest request)
    {
        if (!request.RouteParams.TryGetValue("id", out var rawId) || string.IsNullOrWhiteSpace(rawId))
            return Task.FromResult(HttpResponse.Error("Missing required route parameter 'id'", 400));

        var id = Uri.UnescapeDataString(rawId);
        var entry = NetworkStore.GetById(id);
        return Task.FromResult(entry != null
            ? DevFlowJson.Json(entry)
            : HttpResponse.Error($"Network request '{id}' not found", 404));
    }

    private Task<HttpResponse> HandleNetworkClearAsync(HttpRequest request)
    {
        NetworkStore.Clear();
        return Task.FromResult(DevFlowJson.Json(new Dictionary<string, object?> { ["success"] = true }));
    }

    private async Task<HttpResponse> HandleStatusAsync(HttpRequest request)
    {
        var application = await GetApplicationNameAsync().ConfigureAwait(false);
        var status = new Dictionary<string, object?>
        {
            ["name"] = AgentName,
            ["id"] = AgentId,
            ["framework"] = FrameworkName,
            ["version"] = GetType().Assembly.GetName().Version?.ToString() ?? "0.0.0",
            ["running"] = true,
            ["port"] = Port,
            ["application"] = application,
            ["capabilities"] = GetCapabilities(),
            // The same facts in the sections of the shared contract. The broker's USB bridge for iOS devices reads
            // them to name the app and to notice that it was restarted.
            ["agent"] = new Dictionary<string, object?>
            {
                ["name"] = AgentName,
                ["version"] = AgentVersion,
                ["framework"] = FrameworkName,
                ["frameworkId"] = FrameworkName,
                ["frameworkVersion"] = Environment.Version.ToString(),
                ["uiFramework"] = UiFrameworkName,
                ["sessionId"] = _sessionId,
            },
            ["device"] = new Dictionary<string, object?>
            {
                ["id"] = DeviceIdentifier,
                ["platform"] = PlatformName,
            },
            ["app"] = new Dictionary<string, object?>
            {
                ["name"] = application,
                ["packageId"] = AppPackageId,
                ["version"] = AppVersionString,
                ["build"] = AppBuildString,
                ["processId"] = Environment.ProcessId,
            },
        };
        return DevFlowJson.Json(status);
    }

    private async Task<HttpResponse> HandleTreeAsync(HttpRequest request)
    {
        var tree = await BuildTreeAsync().ConfigureAwait(false);

        // The upstream contract answers with a bare JSON array by default and only wraps it in an object
        // when asked, so that a client built on the shared AgentClient can deserialize the tree instead of
        // silently seeing nothing. The revision hash comes from upstream's own VisualTreeRevision so both
        // sides agree on when a captured tree went stale.
        if (request.QueryParams.TryGetValue("depth", out var depthValue)
            && int.TryParse(depthValue, out var maxDepth)
            && maxDepth > 0)
        {
            tree = TrimTree(tree, maxDepth);
        }

        var envelope = request.QueryParams.TryGetValue("envelope", out var envelopeValue)
            && bool.TryParse(envelopeValue, out var parsedEnvelope)
            && parsedEnvelope;

        return envelope
            ? DevFlowJson.Json(new Dictionary<string, object?>
            {
                ["revision"] = VisualTreeRevision.ComputeTree(tree),
                ["elements"] = tree,
            })
            : DevFlowJson.Json(tree);
    }

    /// <summary>
    /// Drops descendants deeper than <paramref name="maxDepth"/>, counting the roots as depth 1.
    /// </summary>
    /// <remarks>
    /// Applied here rather than in each agent so that <c>depth</c> behaves the same across the desktop
    /// frameworks without every one of them having to grow a depth-aware tree walker.
    /// </remarks>
    private static List<ElementInfo> TrimTree(List<ElementInfo> tree, int maxDepth)
    {
        var trimmed = new List<ElementInfo>(tree.Count);
        foreach (var element in tree)
        {
            trimmed.Add(TrimElement(element, maxDepth, depth: 1));
        }

        return trimmed;
    }

    private static ElementInfo TrimElement(ElementInfo element, int maxDepth, int depth)
    {
        var hasChildren = element.Children is { Count: > 0 };

        if (!hasChildren)
        {
            return element;
        }

        // At the depth limit the element itself is still returned, but its subtree is dropped: a caller that
        // asked for depth 1 wants the roots and no children, not the whole tree unchanged.
        var children = depth >= maxDepth
            ? new List<ElementInfo>()
            : TrimChildren(element.Children!, maxDepth, depth + 1);

        return Copy(element, children);
    }

    private static List<ElementInfo> TrimChildren(List<ElementInfo> children, int maxDepth, int depth)
    {
        var trimmed = new List<ElementInfo>(children.Count);
        foreach (var child in children)
        {
            trimmed.Add(TrimElement(child, maxDepth, depth));
        }

        return trimmed;
    }

    private static ElementInfo Copy(ElementInfo element, List<ElementInfo> children)
    {
        return new ElementInfo
        {
            Id = element.Id,
            ParentId = element.ParentId,
            Type = element.Type,
            FullType = element.FullType,
            Framework = element.Framework,
            AutomationId = element.AutomationId,
            Text = element.Text,
            Role = element.Role,
            IsVisible = element.IsVisible,
            IsEnabled = element.IsEnabled,
            IsFocused = element.IsFocused,
            Traits = element.Traits,
            Gestures = element.Gestures,
            Bounds = element.Bounds,
            WindowBounds = element.WindowBounds,
            Children = children,
        };
    }

    /// <summary>
    /// Serves <c>GET /api/v1/ui/elements/{id}/properties/{name}</c> from the tree snapshot.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The upstream base registers this route but answers not_supported until a platform overrides it,
    /// because the live UI object is framework specific. Reading the <see cref="ElementInfo"/> the walk just
    /// produced answers the properties an agent actually asserts on - text, visibility, enabled state,
    /// opacity, automation id and the framework-specific extras - with one implementation for every desktop
    /// framework rather than seven.
    /// </para>
    /// <para>
    /// Values are formatted to strings because that is what the shared client compares against, and it keeps
    /// a missing property distinguishable from a null one: unknown names return 404, which the client
    /// surfaces as null.
    /// </para>
    /// </remarks>
    protected override async Task<HttpResponse> HandleProperty(HttpRequest request)
    {
        if (!request.RouteParams.TryGetValue("id", out var id) || string.IsNullOrWhiteSpace(id))
            return HttpResponse.Error("Element ID required");

        if (!request.RouteParams.TryGetValue("name", out var propertyName) || string.IsNullOrWhiteSpace(propertyName))
            return HttpResponse.Error("Property name required");

        var element = await FindElementAsync(id).ConfigureAwait(false);
        if (element is null)
            return HttpResponse.NotFound($"Element '{id}' not found");

        if (!TryFormatProperty(element, propertyName, out var value))
        {
            if (await ReadLivePropertyAsync(id, propertyName).ConfigureAwait(false) is not { } live)
                return HttpResponse.NotFound($"Property '{propertyName}' not found on element '{id}'");
            value = live.Value;
        }

        return DevFlowJson.Json(new Dictionary<string, object?>
        {
            ["id"] = id,
            ["property"] = propertyName,
            ["value"] = value,
        });
    }

    /// <summary>
    /// Reads a property that is not in the tree snapshot, such as ActualWidth, from the live element. Null when the element
    /// has no such property or the framework's agent does not read them.
    /// </summary>
    protected virtual Task<LiveProperty?> ReadLivePropertyAsync(string elementId, string propertyName)
        => Task.FromResult<LiveProperty?>(null);

    /// <summary>The value of a live element's property as text; <see langword="null"/> is a value too.</summary>
    protected sealed record LiveProperty(string? Value);

    /// <summary>
    /// Serves <c>GET /api/v1/ui/elements/{id}/properties</c> with the names in the tree snapshot. An agent may answer
    /// <see cref="HandleProperty"/> for more (<see cref="ReadLivePropertyAsync"/>).
    /// </summary>
    protected override async Task<HttpResponse> HandlePropertyDescriptors(HttpRequest request)
    {
        if (!request.RouteParams.TryGetValue("id", out var id) || string.IsNullOrWhiteSpace(id))
            return HttpResponse.Error("Element ID required");

        var element = await FindElementAsync(id).ConfigureAwait(false);
        if (element is null)
            return HttpResponse.NotFound($"Element '{id}' not found");

        return DevFlowJson.Json(new Dictionary<string, object?>
        {
            ["id"] = id,
            ["properties"] = ReadableProperties(element),
        });
    }

    /// <summary>
    /// The property names in an element's snapshot, framework extras included.
    /// </summary>
    private static IReadOnlyList<string> ReadableProperties(ElementInfo element)
    {
        var names = new List<string>
        {
            nameof(ElementInfo.Text),
            nameof(ElementInfo.Value),
            nameof(ElementInfo.AutomationId),
            nameof(ElementInfo.Type),
            nameof(ElementInfo.FullType),
            nameof(ElementInfo.IsVisible),
            nameof(ElementInfo.IsEnabled),
            nameof(ElementInfo.IsFocused),
            nameof(ElementInfo.Opacity),
        };

        if (element.FrameworkProperties is { Count: > 0 })
        {
            names.AddRange(element.FrameworkProperties.Keys);
        }

        return names;
    }

    /// <summary>
    /// Resolves a property by name, case-insensitively, and formats it the way the shared client expects.
    /// </summary>
    private static bool TryFormatProperty(ElementInfo element, string propertyName, out string? value)
    {
        value = null;

        // Framework properties are matched first: they are the framework-specific names a caller would ask
        // for, and a collision with a protocol name would otherwise depend on dictionary ordering.
        if (element.FrameworkProperties is not null)
        {
            foreach (var pair in element.FrameworkProperties)
            {
                if (string.Equals(pair.Key, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    value = pair.Value;
                    return true;
                }
            }
        }

        switch (propertyName.ToLowerInvariant())
        {
            case "text":
                value = element.Text;
                return true;
            case "value":
                value = element.Value;
                return true;
            case "automationid":
                value = element.AutomationId;
                return true;
            case "type":
                value = element.Type;
                return true;
            case "fulltype":
                value = element.FullType;
                return true;
            case "isvisible":
                value = element.IsVisible.ToString();
                return true;
            case "isenabled":
                value = element.IsEnabled.ToString();
                return true;
            case "isfocused":
                value = element.IsFocused.ToString();
                return true;
            case "opacity":
                value = element.Opacity.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                return true;
            default:
                return false;
        }
    }

    private async Task<HttpResponse> HandleElementAsync(HttpRequest request)
    {
        if (!request.RouteParams.TryGetValue("id", out var rawId) || string.IsNullOrWhiteSpace(rawId))
            return HttpResponse.Error("Missing required route parameter 'id'", 400);

        var id = Uri.UnescapeDataString(rawId);
        var element = await FindElementAsync(id).ConfigureAwait(false);
        return element is null ? HttpResponse.NotFound($"Element '{id}' not found") : DevFlowJson.Json(element);
    }

    private async Task<HttpResponse> HandleQueryAsync(HttpRequest request)
    {
        request.QueryParams.TryGetValue("type", out var type);
        request.QueryParams.TryGetValue("automationId", out var automationId);
        request.QueryParams.TryGetValue("text", out var text);
        var maxResults = QueryInt(request, "maxResults", 50, 1, 500);
        var maxDepth = QueryInt(request, "maxDepth", 24, 1, 96);

        if (type == null && automationId == null && text == null)
            return HttpResponse.Error("At least one query parameter required: type, automationId, text", 400);

        var results = await QueryElementsAsync(type, automationId, text, maxResults, maxDepth).ConfigureAwait(false);
        return DevFlowJson.Json(results);
    }

    private static int QueryInt(HttpRequest request, string name, int defaultValue, int min, int max)
    {
        if (!request.QueryParams.TryGetValue(name, out var raw) || !int.TryParse(raw, out var value))
            return defaultValue;

        return Math.Clamp(value, min, max);
    }

    private async Task<HttpResponse> HandleScreenshotAsync(HttpRequest request)
    {
        request.QueryParams.TryGetValue("id", out var elementId);
        request.QueryParams.TryGetValue("selector", out var selector);
        var bytes = await CaptureScreenshotAsync(
            string.IsNullOrWhiteSpace(elementId) ? null : elementId,
            string.IsNullOrWhiteSpace(selector) ? null : selector).ConfigureAwait(false);
        return bytes != null ? HttpResponse.Png(bytes) : HttpResponse.Error("Screenshot capture failed", 500);
    }

    private async Task<HttpResponse> HandleWebViewContextsAsync(HttpRequest request)
    {
        var contexts = await GetWebViewContextsAsync().ConfigureAwait(false);
        return DevFlowJson.Json(contexts ?? new Dictionary<string, object?> { ["contexts"] = new List<object>() });
    }

    private async Task<HttpResponse> HandleWebViewScreenshotAsync(HttpRequest request)
    {
        request.QueryParams.TryGetValue("context", out var contextId);
        var bytes = await CaptureWebViewScreenshotAsync(string.IsNullOrWhiteSpace(contextId) ? null : contextId).ConfigureAwait(false);
        return bytes != null ? HttpResponse.Png(bytes) : HttpResponse.Error("WebView screenshot capture failed", 500);
    }

    private async Task<HttpResponse> HandleWebViewCdpAsync(HttpRequest request)
    {
        var payload = request.BodyAs<WebViewCdpRequest>();
        if (payload == null || string.IsNullOrWhiteSpace(payload.Method))
            return HttpResponse.Error("Request must include a JSON body with a 'method' field", 400);

        var result = await SendWebViewCdpCommandAsync(payload.Context, payload.Method, payload.Params).ConfigureAwait(false);
        return result != null ? DevFlowJson.Json(result) : HttpResponse.Error("WebView CDP command failed", 500);
    }

    private async Task<HttpResponse> HandleTapAsync(HttpRequest request)
    {
        var payload = request.BodyAs<TapRequest>();
        var target = payload?.Target;
        if (string.IsNullOrWhiteSpace(target))
            return HttpResponse.Error("Request must include a JSON body with an 'id' or 'elementId' field", 400);

        var result = await TryTapResponseAsync(target).ConfigureAwait(false);
        return result != null ? DevFlowJson.Json(result) : HttpResponse.Error($"Tap target '{target}' could not be activated", 404);
    }

    /// <summary>
    /// POST /api/v1/ui/actions/right-tap — right-click an element by id to open its context menu.
    /// Body: { "id": "&lt;id&gt;" }. Mirrors /api/v1/ui/actions/tap but injects a secondary (right) click.
    /// </summary>
    private async Task<HttpResponse> HandleRightTapAsync(HttpRequest request)
    {
        var payload = request.BodyAs<TapRequest>();
        if (payload == null || string.IsNullOrWhiteSpace(payload.Id))
            return HttpResponse.Error("Request must include a JSON body with an 'id' field", 400);

        var result = await TryRightTapResponseAsync(payload.Id).ConfigureAwait(false);
        return result != null
            ? DevFlowJson.Json(result)
            : HttpResponse.Error($"Right-tap target '{payload.Id}' could not be activated", 404);
    }

    protected virtual Task<object?> TryRightTapResponseAsync(string elementId)
        => Task.FromResult<object?>(null);

    private async Task<HttpResponse> HandleScrollAsync(HttpRequest request)
    {
        var payload = request.BodyAs<ScrollRequest>();
        if (string.IsNullOrWhiteSpace(payload?.Target))
            return HttpResponse.Error("Request must include a JSON body with an 'id' field", 400);

        var result = await TryScrollResponseAsync(payload.Target!, payload.DeltaX, payload.DeltaY).ConfigureAwait(false);
        return result != null ? DevFlowJson.Json(result) : HttpResponse.Error($"Scroll target '{payload.Target}' could not be scrolled", 404);
    }

    private async Task<HttpResponse> HandleDragAsync(HttpRequest request)
    {
        var payload = request.BodyAs<DragRequest>();
        if (payload == null)
            return HttpResponse.Error("Request must include a JSON body", 400);

        var result = await TryDragResponseAsync(payload).ConfigureAwait(false);
        return result != null
            ? DevFlowJson.Json(result)
            : HttpResponse.Error("Drag is not supported by this agent", 501);
    }

    private async Task<HttpResponse> HandleMoveAsync(HttpRequest request)
    {
        var payload = request.BodyAs<MoveRequest>();
        if (payload == null || (string.IsNullOrWhiteSpace(payload.ElementId) &&
            (!payload.X.HasValue || !payload.Y.HasValue)))
            return HttpResponse.Error("elementId or both x and y are required", 400);

        var result = await TryMoveResponseAsync(payload).ConfigureAwait(false);
        return result != null
            ? DevFlowJson.Json(result)
            : HttpResponse.Error("Mouse move is not supported by this agent", 501);
    }

    protected virtual Task<object?> TryMoveResponseAsync(MoveRequest request)
        => Task.FromResult<object?>(null);

    protected sealed class MoveRequest
    {
        public string? ElementId { get; set; }
        public double? X { get; set; }
        public double? Y { get; set; }
        public bool Global { get; set; } = true;
    }

    /// <summary>
    /// POST /api/v1/ui/actions/click — inject a global-coordinate left-click.
    /// Body: { "x": number, "y": number, "global": true }
    /// When global=true, x/y are absolute screen coordinates (no scaling).
    /// When global=false (default), x/y are window-relative logical points.
    /// The click is implemented as: MouseMoved → LeftMouseDown → LeftMouseUp via CGEvent on macOS.
    /// This is preferred over /api/v1/ui/actions/tap (which requires an element ID) for elements
    /// that do not have x:AutomationProperties.AutomationId set.
    /// </summary>
    private async Task<HttpResponse> HandleClickAsync(HttpRequest request)
    {
        var payload = request.BodyAs<ClickRequest>();
        if (payload == null)
            return HttpResponse.Error("Request must include a JSON body with x and y", 400);
        if (payload.X == null || payload.Y == null)
            return HttpResponse.Error("Both x and y are required", 400);

        var result = await TryClickResponseAsync(payload).ConfigureAwait(false);
        return result != null
            ? DevFlowJson.Json(result)
            : HttpResponse.Error("Click is not supported by this agent", 501);
    }

    protected virtual Task<object?> TryClickResponseAsync(ClickRequest request)
        => Task.FromResult<object?>(null);

    /// <summary>
    /// POST /api/v1/ui/actions/press — press and HOLD a mouse button at global screen coordinates
    /// (does not release). Body: { "x": number, "y": number }. Pair with /actions/drag-move (repeat as
    /// needed to traverse multiple points while held) and /actions/release. Exists so a caller can
    /// inspect live UI state (e.g. which drop-target indicators are currently showing) BETWEEN steps of
    /// a drag gesture, which a single monolithic /actions/drag call cannot do.
    /// </summary>
    private async Task<HttpResponse> HandlePressAsync(HttpRequest request)
    {
        var payload = request.BodyAs<ClickRequest>();
        if (payload == null || payload.X == null || payload.Y == null)
            return HttpResponse.Error("Both x and y are required", 400);

        var result = await TryPressResponseAsync(payload).ConfigureAwait(false);
        return result != null
            ? DevFlowJson.Json(result)
            : HttpResponse.Error("Press is not supported by this agent", 501);
    }

    protected virtual Task<object?> TryPressResponseAsync(ClickRequest request)
        => Task.FromResult<object?>(null);

    /// <summary>
    /// POST /api/v1/ui/actions/drag-move — move the pointer to global screen coordinates WHILE a
    /// button pressed via /actions/press is still held (a real "dragged" move, distinct from
    /// /actions/move's plain hover move). Body: { "x": number, "y": number }.
    /// </summary>
    private async Task<HttpResponse> HandleDragMoveAsync(HttpRequest request)
    {
        var payload = request.BodyAs<ClickRequest>();
        if (payload == null || payload.X == null || payload.Y == null)
            return HttpResponse.Error("Both x and y are required", 400);

        var result = await TryDragMoveResponseAsync(payload).ConfigureAwait(false);
        return result != null
            ? DevFlowJson.Json(result)
            : HttpResponse.Error("Drag-move is not supported by this agent", 501);
    }

    protected virtual Task<object?> TryDragMoveResponseAsync(ClickRequest request)
        => Task.FromResult<object?>(null);

    /// <summary>
    /// POST /api/v1/ui/actions/release — release a mouse button previously held via /actions/press, at
    /// global screen coordinates. Body: { "x": number, "y": number }.
    /// </summary>
    private async Task<HttpResponse> HandleReleaseAsync(HttpRequest request)
    {
        var payload = request.BodyAs<ClickRequest>();
        if (payload == null || payload.X == null || payload.Y == null)
            return HttpResponse.Error("Both x and y are required", 400);

        var result = await TryReleaseResponseAsync(payload).ConfigureAwait(false);
        return result != null
            ? DevFlowJson.Json(result)
            : HttpResponse.Error("Release is not supported by this agent", 501);
    }

    protected virtual Task<object?> TryReleaseResponseAsync(ClickRequest request)
        => Task.FromResult<object?>(null);

    /// <summary>
    /// POST /api/v1/ui/actions/keydown — press AND HOLD a real OS-level key (not an element-scoped
    /// semantic key event like /actions/key), so a game/editor viewport that only listens to real
    /// input can be driven with a key held across several frames (WASD-style movement). Body:
    /// { "key": "w" }. Release with /actions/keyup.
    /// </summary>
    private async Task<HttpResponse> HandleKeyDownAsync(HttpRequest request)
    {
        var payload = request.BodyAs<KeyRequest>();
        if (payload == null || string.IsNullOrWhiteSpace(payload.Key))
            return HttpResponse.Error("key is required", 400);

        var result = await TryKeyDownResponseAsync(payload.Key).ConfigureAwait(false);
        return result != null
            ? DevFlowJson.Json(result)
            : HttpResponse.Error("Keydown is not supported by this agent", 501);
    }

    protected virtual Task<object?> TryKeyDownResponseAsync(string key)
        => Task.FromResult<object?>(null);

    /// <summary>
    /// POST /api/v1/ui/actions/keyup — release a key previously held via /actions/keydown.
    /// Body: { "key": "w" }.
    /// </summary>
    private async Task<HttpResponse> HandleKeyUpAsync(HttpRequest request)
    {
        var payload = request.BodyAs<KeyRequest>();
        if (payload == null || string.IsNullOrWhiteSpace(payload.Key))
            return HttpResponse.Error("key is required", 400);

        var result = await TryKeyUpResponseAsync(payload.Key).ConfigureAwait(false);
        return result != null
            ? DevFlowJson.Json(result)
            : HttpResponse.Error("Keyup is not supported by this agent", 501);
    }

    protected virtual Task<object?> TryKeyUpResponseAsync(string key)
        => Task.FromResult<object?>(null);

    /// <summary>
    /// GET /api/v1/ui/input-source — the application's current keyboard input source id (a layout
    /// such as com.apple.keylayout.ABC or an input method). A Pinyin/IME source composes real key
    /// events into its characters before the app sees them, so a driver that types must check or
    /// select a plain layout first.
    /// </summary>
    private async Task<HttpResponse> HandleInputSourceAsync(HttpRequest request)
    {
        var result = await TryInputSourceResponseAsync().ConfigureAwait(false);
        return result != null
            ? DevFlowJson.Json(result)
            : HttpResponse.Error("Input source information is not supported by this agent", 501);
    }

    /// <summary>
    /// POST /api/v1/ui/input-source — select an enabled input source. Body: { "id": "..." }. Runs
    /// in the application process because TISSelectInputSource from another process only changes
    /// the source of whichever app is frontmost at that moment.
    /// </summary>
    private async Task<HttpResponse> HandleSelectInputSourceAsync(HttpRequest request)
    {
        var payload = request.BodyAs<InputSourceRequest>();
        if (payload == null || string.IsNullOrWhiteSpace(payload.Id))
            return HttpResponse.Error("id is required", 400);

        var result = await TrySelectInputSourceResponseAsync(payload.Id).ConfigureAwait(false);
        return result != null
            ? DevFlowJson.Json(result)
            : HttpResponse.Error("Selecting an input source is not supported by this agent", 501);
    }

    protected virtual Task<object?> TryInputSourceResponseAsync()
        => Task.FromResult<object?>(null);

    protected virtual Task<object?> TrySelectInputSourceResponseAsync(string id)
        => Task.FromResult<object?>(null);

    protected sealed class ClickRequest
    {
        public double? X { get; set; }
        public double? Y { get; set; }
        /// <summary>When true, X/Y are absolute global screen points (same space as CGEvent mouse coords).</summary>
        public bool Global { get; set; } = true;
        /// <summary>Number of clicks (1=single, 2=double).</summary>
        public int ClickCount { get; set; } = 1;
        /// <summary>
        /// Mouse button for press/drag-move/release: "left" (default), "right" or "middle". Responses
        /// echo the button actually used, so a caller can confirm it took effect rather than assuming.
        /// </summary>
        public string? Button { get; set; }
    }

    private async Task<HttpResponse> HandleFillAsync(HttpRequest request)
    {
        var payload = request.BodyAs<FillRequest>();
        if (payload == null || string.IsNullOrWhiteSpace(payload.ElementId) || payload.Text == null)
            return HttpResponse.Error("elementId and text are required", 400);

        var result = await TryFillResponseAsync(payload.ElementId, payload.Text).ConfigureAwait(false);
        return result != null ? DevFlowJson.Json(result) : HttpResponse.Error("Element does not accept text input", 404);
    }

    private async Task<HttpResponse> HandleClearAsync(HttpRequest request)
    {
        var payload = request.BodyAs<ActionRequest>();
        if (payload == null || string.IsNullOrWhiteSpace(payload.ElementId))
            return HttpResponse.Error("elementId is required", 400);

        var result = await TryClearResponseAsync(payload.ElementId).ConfigureAwait(false);
        return result != null ? DevFlowJson.Json(result) : HttpResponse.Error("Element does not accept text input", 404);
    }

    private async Task<HttpResponse> HandleKeyAsync(HttpRequest request)
    {
        var payload = request.BodyAs<KeyRequest>();
        if (payload == null || (string.IsNullOrWhiteSpace(payload.Key) && string.IsNullOrWhiteSpace(payload.Text)))
            return HttpResponse.Error("key or text is required", 400);

        var result = await TryKeyAsync(payload.ElementId, payload.Key, payload.Text).ConfigureAwait(false);
        return result != null ? DevFlowJson.Json(result) : HttpResponse.Error("Key action failed", 404);
    }

    private async Task<HttpResponse> HandleFocusAsync(HttpRequest request)
    {
        var payload = request.BodyAs<ActionRequest>();
        if (payload == null || string.IsNullOrWhiteSpace(payload.ElementId))
            return HttpResponse.Error("elementId is required", 400);

        var result = await TryFocusResponseAsync(payload.ElementId).ConfigureAwait(false);
        return result != null ? DevFlowJson.Json(result) : HttpResponse.Error("Element could not be focused", 404);
    }

    private async Task<HttpResponse> HandleBackAsync(HttpRequest request)
    {
        var result = await TryBackResponseAsync().ConfigureAwait(false);
        return result != null ? DevFlowJson.Json(result) : HttpResponse.Error("Back navigation failed", 404);
    }

    private async Task<HttpResponse> HandleBatchAsync(HttpRequest request)
    {
        var payload = request.BodyAs<BatchRequest>();
        if (payload?.Actions == null || payload.Actions.Count == 0)
            return HttpResponse.Error("actions are required", 400);

        var results = new List<object>(payload.Actions.Count);
        var allSucceeded = true;

        foreach (var action in payload.Actions)
        {
            var actionName = (action.Action ?? action.Type ?? string.Empty).Trim().ToLowerInvariant();
            HttpResponse response;

            switch (actionName)
            {
                case "tap":
                    response = await HandleTapAsync(new HttpRequest { Method = "POST", Body = AgentJson.Serialize(new TapRequest { Id = action.ElementId }) }).ConfigureAwait(false);
                    break;
                case "right-tap":
                    response = await HandleRightTapAsync(new HttpRequest { Method = "POST", Body = AgentJson.Serialize(new TapRequest { Id = action.ElementId }) }).ConfigureAwait(false);
                    break;
                case "fill":
                    response = await HandleFillAsync(new HttpRequest { Method = "POST", Body = AgentJson.Serialize(new FillRequest { ElementId = action.ElementId, Text = action.Text ?? string.Empty }) }).ConfigureAwait(false);
                    break;
                case "clear":
                    response = await HandleClearAsync(new HttpRequest { Method = "POST", Body = AgentJson.Serialize(new ActionRequest { ElementId = action.ElementId }) }).ConfigureAwait(false);
                    break;
                case "focus":
                    response = await HandleFocusAsync(new HttpRequest { Method = "POST", Body = AgentJson.Serialize(new ActionRequest { ElementId = action.ElementId }) }).ConfigureAwait(false);
                    break;
                case "scroll":
                    response = await HandleScrollAsync(new HttpRequest { Method = "POST", Body = AgentJson.Serialize(new ScrollRequest { Id = action.ElementId, DeltaX = action.DeltaX, DeltaY = action.DeltaY }) }).ConfigureAwait(false);
                    break;
                case "back":
                    response = await HandleBackAsync(new HttpRequest { Method = "POST" }).ConfigureAwait(false);
                    break;
                case "key":
                    response = await HandleKeyAsync(new HttpRequest { Method = "POST", Body = AgentJson.Serialize(new KeyRequest { ElementId = action.ElementId, Key = action.Key, Text = action.Text }) }).ConfigureAwait(false);
                    break;
                default:
                    response = HttpResponse.Error($"Unsupported batch action '{actionName}'", 400);
                    break;
            }

            var succeeded = response.StatusCode < 400;
            allSucceeded &= succeeded;
            results.Add(new Dictionary<string, object?> { ["action"] = actionName, ["success"] = succeeded, ["statusCode"] = response.StatusCode, ["response"] = response.Body });
            if (!succeeded && !payload.ContinueOnError)
                break;
        }

        return DevFlowJson.Json(new Dictionary<string, object?> { ["success"] = allSucceeded, ["results"] = results });
    }

    private async Task<HttpResponse> HandleThemeGetAsync(HttpRequest request)
    {
        var theme = await GetThemeAsync().ConfigureAwait(false);
        return theme != null ? DevFlowJson.Json(theme) : HttpResponse.Error("Theme information unavailable", 500);
    }

    private async Task<HttpResponse> HandleThemeSetAsync(HttpRequest request)
    {
        var payload = request.BodyAs<ThemeSetRequest>();
        if (payload == null || string.IsNullOrWhiteSpace(payload.Theme))
            return HttpResponse.Error("theme is required", 400);

        var result = await SetThemeAsync(payload.Theme).ConfigureAwait(false);
        return result != null ? DevFlowJson.Json(result) : HttpResponse.Error("Theme could not be changed", 400);
    }

    private sealed class TapRequest
    {
        public string? Id { get; set; }

        /// <summary>
        /// Alias for <see cref="Id"/>. Upstream's own AgentClient sends <c>elementId</c> for every action,
        /// while this agent originally only accepted <c>id</c>, so a client built on that library - the MCP
        /// server, for one - silently failed to tap anything. Accepting both keeps older callers working.
        /// </summary>
        public string? ElementId { get; set; }

        public string? Target => string.IsNullOrWhiteSpace(Id) ? ElementId : Id;
    }

    private sealed class ScrollRequest
    {
        public string? Id { get; set; }

        /// <summary>Alias for <see cref="Id"/>; see <see cref="TapRequest.ElementId"/>.</summary>
        public string? ElementId { get; set; }

        public double DeltaX { get; set; }
        public double DeltaY { get; set; }

        public string? Target => string.IsNullOrWhiteSpace(Id) ? ElementId : Id;
    }

    private sealed class FillRequest
    {
        public string? ElementId { get; set; }
        public string? Text { get; set; }
    }

    /// <summary>
    /// Body for <c>POST /api/v1/ui/actions/drag</c>. Drives a real OS-level
    /// press → drag → release. Source/target may be given as element ids
    /// (resolved to their on-screen centre) and/or absolute screen points;
    /// a delta (<see cref="Dx"/>/<see cref="Dy"/>) offsets the source.
    /// </summary>
    protected sealed class DragRequest
    {
        public string? FromId { get; set; }
        public string? ToId { get; set; }
        public double? FromX { get; set; }
        public double? FromY { get; set; }
        public double? ToX { get; set; }
        public double? ToY { get; set; }
        public double? Dx { get; set; }
        public double? Dy { get; set; }
        public int? Steps { get; set; }
        /// <summary>When true (the default — matches <see cref="ClickRequest.Global"/> and
        /// <see cref="MoveRequest.Global"/>), From/To are absolute global screen points (no
        /// window-origin/scale mapping). When false, From/To are window-relative screenshot
        /// pixels, converted via window origin + display scale. Before this default was
        /// aligned, omitting "global" made /actions/drag silently take the screenshot-pixel
        /// path while /actions/click and /actions/move took the global-point path for the
        /// same omitted field — the same coordinates meant different things depending on
        /// which endpoint received them (e.g. on a 2x Retina display, drag's screenshot-pixel
        /// path divides by the display scale, so the same input landed at half the intended
        /// position compared to click/move).</summary>
        public bool Global { get; set; } = true;
    }

    private sealed class ActionRequest
    {
        public string? ElementId { get; set; }
    }

    private sealed class KeyRequest
    {
        public string? ElementId { get; set; }
        public string? Key { get; set; }
        public string? Text { get; set; }
    }

    private sealed class InputSourceRequest
    {
        public string? Id { get; set; }
    }

    private sealed class WebViewCdpRequest
    {
        public string? Context { get; set; }
        public string? Method { get; set; }
        public JsonElement? Params { get; set; }
    }

    private new sealed class BatchRequest
    {
        public bool ContinueOnError { get; set; }
        public List<BatchActionRequest> Actions { get; set; } = [];
    }

    private new sealed class BatchActionRequest
    {
        public string? Action { get; set; }
        public string? Type { get; set; }
        public string? ElementId { get; set; }
        public string? Text { get; set; }
        public string? Key { get; set; }
        public double DeltaX { get; set; }
        public double DeltaY { get; set; }
    }

    private sealed class ThemeSetRequest
    {
        public string? Theme { get; set; }
    }

    private sealed class InvokeActionEntry
    {
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string DeclaringType { get; set; } = string.Empty;
        public MethodInfo Method { get; set; } = null!;
        public object? Target { get; set; }
        public bool RequiresUIThread { get; set; }
    }

    private sealed class InvokeActionRequest
    {
        public JsonElement[]? Args { get; set; }
    }

    protected virtual Task<IReadOnlyList<object>> GetInvokeActionTargetsAsync()
        => Task.FromResult<IReadOnlyList<object>>(Array.Empty<object>());

    /// <summary>
    /// Whether <paramref name="assembly"/> can contain a method marked <see cref="DevFlowActionAttribute"/>:
    /// it has to be the assembly that defines the attribute or one that references it. Most of a
    /// process (the runtime, the UI framework, compilers) does neither, and is never reflected over.
    /// </summary>
    internal static bool MayDeclareActions(Assembly assembly)
    {
        if (assembly.IsDynamic)
            return false;

        var attributeAssembly = typeof(DevFlowActionAttribute).Assembly;
        if (assembly == attributeAssembly)
            return true;

        string? attributeAssemblyName = attributeAssembly.GetName().Name;
        AssemblyName[] references;
        try { references = assembly.GetReferencedAssemblies(); } catch { return false; }

        foreach (var reference in references)
        {
            if (string.Equals(reference.Name, attributeAssemblyName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>How many assemblies had their types read for actions so far; for tests.</summary>
    internal int ActionAssemblyTypeScans => Volatile.Read(ref _actionAssemblyTypeScans);

    /// <summary>The names of the actions found so far, after looking at any assembly loaded since; for tests.</summary>
    internal IReadOnlyList<string> DiscoverActionNames() => Array.ConvertAll(DiscoverActions(), a => a.Name);

    // Adds the actions of one assembly. The first action of a name wins, as it did when every
    // assembly was read on each pass: assemblies are examined in load order.
    private void AddActionDefinitions(Assembly asm)
    {
        foreach (var type in LoadableTypes(asm.GetTypes))
        {
            // A type whose members or attributes cannot be loaded (a missing optional dependency)
            // must not hide the actions of every other type: the assembly is not read again.
            try { AddActionDefinitions(type); } catch { }
        }
    }

    /// <summary>
    /// The types of an assembly that load. One type that cannot (it derives from a class of an
    /// assembly the app does not ship, such as Windows Forms on macOS) must not hide the others.
    /// </summary>
    internal static IEnumerable<Type> LoadableTypes(Func<Type[]> getTypes)
    {
        try { return getTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null)!; }
        catch { return Array.Empty<Type>(); }
    }

    private void AddActionDefinitions(Type type)
    {
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            var attr = method.GetCustomAttribute<DevFlowActionAttribute>();
            if (attr == null || !_discoveredActionNames.Add(attr.Name))
                continue;

            _discoveredActions.Add(new InvokeActionEntry
            {
                Name = attr.Name,
                Description = attr.Description,
                DeclaringType = type.FullName ?? type.Name,
                Method = method,
                RequiresUIThread = method.DeclaringType?.GetCustomAttribute<DevFlowUIThreadAttribute>() != null
            });
        }

        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            var attr = method.GetCustomAttribute<DevFlowActionAttribute>();
            if (attr == null || !_discoveredActionNames.Add(attr.Name))
                continue;

            _discoveredActions.Add(new InvokeActionEntry
            {
                Name = attr.Name,
                Description = attr.Description,
                DeclaringType = type.FullName ?? type.Name,
                Method = method,
                RequiresUIThread = true
            });
        }
    }

    private InvokeActionEntry[] DiscoverActions()
    {
        // Requests arrive on several threads; the lists below are shared.
        lock (_actionDiscoveryGate)
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            if (assemblies.Length == _cachedAssemblyCount)
                return _cachedActionDefinitions;

            foreach (var asm in assemblies)
            {
                if (_examinedActionAssemblies.TryGetValue(asm, out _))
                    continue;

                _examinedActionAssemblies.Add(asm, _actionDiscoveryGate);
                if (!MayDeclareActions(asm))
                    continue;

                _actionAssemblyTypeScans++;
                AddActionDefinitions(asm);
            }

            // Compared with what is published, not with a count taken in this call: whatever an
            // interrupted earlier call had already added is published by the next one.
            if (_discoveredActions.Count != _cachedActionDefinitions.Length)
                _cachedActionDefinitions = _discoveredActions.ToArray();
            _cachedAssemblyCount = assemblies.Length;
            return _cachedActionDefinitions;
        }
    }

    private async Task<InvokeActionEntry?> ResolveActionAsync(string actionName)
    {
        var definition = Array.Find(DiscoverActions(), a => string.Equals(a.Name, actionName, StringComparison.OrdinalIgnoreCase));
        if (definition == null || definition.Method.IsStatic)
            return definition;

        foreach (var target in await GetInvokeActionTargetsAsync().ConfigureAwait(false))
        {
            if (!definition.Method.DeclaringType!.IsInstanceOfType(target))
                continue;

            return new InvokeActionEntry
            {
                Name = definition.Name,
                Description = definition.Description,
                DeclaringType = definition.DeclaringType,
                Method = definition.Method,
                Target = target,
                RequiresUIThread = definition.RequiresUIThread
            };
        }

        return null;
    }

    private static object? ConvertInvokeArg(Type targetType, JsonElement argElement)
    {
        var t = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (argElement.ValueKind == JsonValueKind.Null)
            return null;
        if (t == typeof(string))
            return argElement.GetString();
        if (t == typeof(int))
            return argElement.ValueKind == JsonValueKind.Number ? argElement.GetInt32() : int.Parse(argElement.GetString()!);
        if (t == typeof(long))
            return argElement.ValueKind == JsonValueKind.Number ? argElement.GetInt64() : long.Parse(argElement.GetString()!);
        if (t == typeof(double))
            return argElement.ValueKind == JsonValueKind.Number ? argElement.GetDouble() : double.Parse(argElement.GetString()!);
        if (t == typeof(bool))
            return argElement.ValueKind == JsonValueKind.True || argElement.ValueKind == JsonValueKind.False ? argElement.GetBoolean() : bool.Parse(argElement.GetString()!);
        if (t.IsEnum)
            return argElement.ValueKind == JsonValueKind.Number
                ? Enum.ToObject(t, argElement.GetInt32())
                : Enum.Parse(t, argElement.GetString()!, true);

        throw new ArgumentException($"Cannot convert JSON {argElement.ValueKind} to {targetType.Name}");
    }

    private static object?[] ConvertInvokeArgs(ParameterInfo[] parameters, JsonElement[]? args)
    {
        var result = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            if (args != null && i < args.Length)
                result[i] = ConvertInvokeArg(parameters[i].ParameterType, args[i]);
            else if (parameters[i].HasDefaultValue)
                result[i] = parameters[i].DefaultValue;
            else
                throw new ArgumentException($"Missing required argument '{parameters[i].Name}' (parameter {i})");
        }

        return result;
    }

    private sealed record InvokeExceptionInfo(
        string Type,
        string Message,
        string? StackTrace,
        string? TargetSite,
        InvokeExceptionInfo? Inner);

    private static InvokeExceptionInfo DescribeException(Exception ex)
    {
        return new InvokeExceptionInfo(
            ex.GetType().FullName ?? ex.GetType().Name,
            ex.Message,
            ex.StackTrace,
            ex.TargetSite?.ToString(),
            ex.InnerException is null ? null : DescribeException(ex.InnerException));
    }

    protected virtual Task<T> DispatchOnUIThreadAsync<T>(Func<T> callback)
    {
        return Task.FromResult(callback());
    }

    private async Task<(bool success, string? returnValue, string? returnType, string? error, InvokeExceptionInfo? exception)> InvokeMethodAsync(InvokeActionEntry action, object?[] args)
    {
        try
        {
            var method = action.Method;
            object? result;
            if (action.RequiresUIThread)
            {
                result = await DispatchOnUIThreadAsync(() => method.Invoke(action.Target, args)).ConfigureAwait(false);
            }
            else
            {
                result = method.Invoke(action.Target, args);
            }
            if (result is Task task)
            {
                await task.ConfigureAwait(false);
                if (task.GetType().IsGenericType)
                {
                    var value = task.GetType().GetProperty("Result")?.GetValue(task);
                    return (true, value?.ToString(), task.GetType().GetGenericArguments()[0].Name, null, null);
                }

                return (true, null, "void", null, null);
            }

            if (method.ReturnType == typeof(void))
                return (true, null, "void", null, null);

            return (true, result?.ToString(), method.ReturnType.Name, null, null);
        }
        catch (TargetInvocationException tie)
        {
            var inner = tie.InnerException ?? tie;
            return (false, null, null, $"{inner.GetType().Name}: {inner.Message}", DescribeException(inner));
        }
        catch (Exception ex)
        {
            return (false, null, null, $"{ex.GetType().Name}: {ex.Message}", DescribeException(ex));
        }
    }

    private async Task<HttpResponse> HandleListInvokeActionsAsync(HttpRequest request)
    {
        var actions = DiscoverActions();
        var result = actions.Select(a => new Dictionary<string, object?>
        {
            ["name"] = a.Name,
            ["description"] = a.Description,
            ["declaringType"] = a.DeclaringType,
            ["parameters"] = a.Method.GetParameters().Select(p => new Dictionary<string, object?>
            {
                ["name"] = p.Name,
                ["type"] = p.ParameterType.Name,
                ["isRequired"] = !p.HasDefaultValue,
            }).ToList(),
        }).ToList();

        return DevFlowJson.Json(new Dictionary<string, object?> { ["actions"] = result });
    }

    private async Task<HttpResponse> HandleInvokeActionAsync(HttpRequest request)
    {
        if (!request.RouteParams.TryGetValue("name", out var actionName) || string.IsNullOrWhiteSpace(actionName))
            return HttpResponse.Error("Action name required", 400);

        var action = await ResolveActionAsync(actionName).ConfigureAwait(false);
        if (action == null)
            return HttpResponse.Error($"Action '{actionName}' not found. Use GET /api/v1/invoke/actions to list available actions.", 404);

        try
        {
            var body = request.BodyAs<InvokeActionRequest>();
            var args = ConvertInvokeArgs(action.Method.GetParameters(), body?.Args);
            var (success, returnValue, returnType, error, exception) = await InvokeMethodAsync(action, args).ConfigureAwait(false);
            return success
                ? DevFlowJson.Json(new { success = true, action = action.Name, returnValue, returnType })
                : HttpResponse.Error(
                    $"Action '{actionName}' failed: {error}",
                    400,
                    reason: "invoke_action_failed",
                    details: new { action = action.Name, exception });
        }
        catch (Exception ex)
        {
            return HttpResponse.Error(
                $"Argument error: {ex.Message}",
                400,
                reason: "invoke_argument_error",
                details: new { action = actionName, exception = DescribeException(ex) });
        }
    }

    /// <summary>
    /// Stops the HTTP server as part of the base disposal chain. Declaring a <c>Dispose</c> here instead
    /// would hide the base implementation, which unsubscribes events, stops the auto UI hooks, and
    /// releases the profiler loop, so none of that would ever run.
    /// </summary>
    protected override void DisposeBackendResources()
    {
        _ = _server.StopAsync();
    }
}
