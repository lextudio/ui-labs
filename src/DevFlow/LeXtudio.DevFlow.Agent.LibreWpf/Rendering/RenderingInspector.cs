using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace LeXtudio.DevFlow.Agent.Wpf.Rendering;

/// <summary>
/// The <c>openavalon.rendering</c> extension: why the application is slow, which elements cause it, and why an element does
/// not look sharp. The Inspector's Rendering tab and the MCP tools read these routes.
/// </summary>
internal sealed class RenderingInspector
{
    internal const string Namespace = "openavalon.rendering";

    private const double DefaultDetailsSeconds = 5;
    private const double MaxDetailsSeconds = 30;
    private const int MaxElements = 100;
    private const int MaxLayoutStarts = 20;

    // When nothing was presented for this long the window counts as idle: WPF draws only when something changes.
    private const double IdleMilliseconds = 500;

    // Work this long without a present means that the UI thread is stuck, not idle.
    private const double BusyMilliseconds = 250;

    private readonly RenderingRecorder _recorder;
    private WpfVisualTreeWalker? _walker;
    private Func<Func<HttpResponse>, Task<HttpResponse>>? _onUiThread;

    public RenderingInspector()
        : this(RenderingRecorder.Shared)
    {
    }

    internal RenderingInspector(RenderingRecorder recorder) => _recorder = recorder;

    /// <summary>Registers the routes, unless this OpenAvalon has no frames to show or the options were used before.</summary>
    public AgentOptions AddTo(AgentOptions options)
    {
        if (!RenderingRecorder.IsSupported || options.Extensions.Any(extension => extension.Namespace == Namespace))
            return options;

        var extension = new AgentExtension(Namespace, "Frame times by stage, expensive elements and drawing quality of an OpenAvalon application.", "1.0.0");
        var readOnly = new ExtensionToolAnnotations { ReadOnly = true, Category = "rendering" };
        extension.MapTool("rendering_summary", "Is the application slow now, and which stage is to blame?", "GET", "/summary",
            request => Task.FromResult(Summary(request)), annotations: readOnly);
        extension.MapTool("rendering_frames", "Presented frames with the time of each stage, after a sequence number.", "GET", "/frames",
            request => Task.FromResult(Frames(request)), annotations: readOnly);
        extension.MapTool("rendering_details_start", "Record what each element costs for a few seconds. It slows the application.", "POST", "/details",
            request => Task.FromResult(StartDetails(request)), annotations: readOnly);
        extension.MapTool("rendering_details_stop", "Stop the details recording early.", "POST", "/details/stop",
            _ => { _recorder.StopDetails(); return Details(null); }, annotations: readOnly);
        extension.MapTool("rendering_details", "The most expensive elements of the last details recording, and which code started the layouts.", "GET", "/details",
            Details, annotations: readOnly);
        extension.MapTool("rendering_trace", "The recorded stages and elements as a Chrome trace, which ui.perfetto.dev opens.", "GET", "/trace",
            _ => Task.FromResult(Trace()), annotations: readOnly);
        extension.MapTool("rendering_explain", "How an element reaches the device's pixels, and what can make it look blurred.", "GET", "/explain",
            Explain, annotations: readOnly);
        extension.MapTool("rendering_capture", "The window's content as the renderer draws it, as a PNG without the title bar.", "GET", "/capture",
            Capture, annotations: readOnly);
        options.Extensions.Add(extension);
        return options;
    }

    public void Attach(WpfVisualTreeWalker walker, Func<Func<HttpResponse>, Task<HttpResponse>> onUiThread)
    {
        _walker = walker;
        _onUiThread = onUiThread;
    }

    internal HttpResponse Summary(HttpRequest request)
    {
        var budget = ReadBudget(request);
        var (frames, seconds) = _recorder.ReadRecent(TimeSpan.FromSeconds(ReadNumber(request, "seconds", 2, 0.5, 10)));
        var verdict = FrameVerdict.Of(frames, budget);
        var result = State(frames.LastOrDefault());
        result["cause"] = verdict.Cause;
        result["verdict"] = Describe(result, verdict);
        result["framesPerSecond"] = Round(RenderedFrameStats.PresentedPerSecond(frames, Math.Max(seconds, 0.001)));
        result["seconds"] = Round(seconds);
        result["frames"] = frames.Count;
        result["overBudget"] = verdict.OverBudget;
        var refresh = frames.LastOrDefault()?.RefreshTicks ?? 0;
        result["budgetMs"] = Milliseconds(budget ?? frames.LastOrDefault()?.BudgetTicks ?? RenderingRecorder.DefaultBudgetTicks);
        // Null when the display's refreshes are unknown. Missed refreshes are then unknown too, not zero.
        result["displayHz"] = refresh > 0 ? Math.Round((double)Stopwatch.Frequency / refresh) : null;
        result["missedRefreshes"] = refresh > 0 ? verdict.Missed : null;
        result["missedWithinBudget"] = refresh > 0 ? verdict.MissedWithinBudget : null;
        result["framesSharingARefresh"] = refresh > 0 ? frames.Count(frame => frame.SharesRefresh) : null;
        result["longestMs"] = frames.Count == 0 ? null : Milliseconds(frames.Max(frame => frame.WorkTicks));
        result["gcPauseMs"] = Milliseconds(frames.Sum(frame => frame.GcPauseTicks));
        var stages = new JsonObject();
        foreach (var stage in Enum.GetValues<FrameStage>())
            stages[StageName(stage)] = frames.Count == 0 ? null : Milliseconds((long)frames.Average(frame => frame.StageTicks[(int)stage]));
        result["averageStageMs"] = stages;
        return Json(result);
    }

    internal HttpResponse Frames(HttpRequest request)
    {
        long? after = request.QueryParams.TryGetValue("after", out var text) && long.TryParse(text, CultureInfo.InvariantCulture, out var value) ? value : null;
        var limit = (int)ReadNumber(request, "limit", 200, 1, RenderingRecorder.FrameCapacity);
        var (frames, missed) = _recorder.ReadFrames(after, limit);
        var result = State(_recorder.ReadFrames(null, 1).Frames.LastOrDefault());
        result["stages"] = Strings(Enum.GetValues<FrameStage>().Select(StageName));
        result["last"] = frames.LastOrDefault()?.Sequence ?? (after is null ? 0 : after);
        result["missed"] = missed;
        result["frames"] = new JsonArray(frames.Select(frame => (JsonNode)new JsonObject
        {
            ["sequence"] = frame.Sequence,
            ["window"] = frame.Target,
            ["atMs"] = Milliseconds(frame.PresentedAt),
            ["workMs"] = Milliseconds(frame.WorkTicks),
            ["intervalMs"] = Milliseconds(frame.IntervalTicks),
            ["refreshMs"] = frame.RefreshTicks > 0 ? Milliseconds(frame.RefreshTicks) : null,
            ["missedRefreshes"] = frame.MissedRefreshes,
            ["gcPauseMs"] = Milliseconds(frame.GcPauseTicks),
            ["stageMs"] = new JsonArray(frame.StageTicks.Select(ticks => (JsonNode)Milliseconds(ticks)).ToArray()),
        }).ToArray());
        return Json(result);
    }

    internal HttpResponse StartDetails(HttpRequest request)
    {
        if (!RenderingRecorder.HasWpfEvents)
            return HttpResponse.Error("This OpenAvalon version does not publish WPF's own events on this platform, so elements cannot be timed.", 501);

        var seconds = DefaultDetailsSeconds;
        if (!string.IsNullOrWhiteSpace(request.Body))
        {
            try
            {
                using var body = JsonDocument.Parse(request.Body);
                if (body.RootElement.ValueKind == JsonValueKind.Object
                    && body.RootElement.TryGetProperty("seconds", out var requested) && requested.TryGetDouble(out var number))
                    seconds = Math.Clamp(number, 0.5, MaxDetailsSeconds);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return HttpResponse.Error("The body must be JSON such as {\"seconds\": 5}.");
            }
        }

        _recorder.StartDetails(TimeSpan.FromSeconds(seconds));
        return Json(new JsonObject { ["recording"] = true, ["seconds"] = seconds });
    }

    private async Task<HttpResponse> Details(HttpRequest? request)
    {
        var (costs, typeNames, seconds) = _recorder.ReadDetails();
        // The events carry WPF's internal element number. Only the elements themselves can say which one they are.
        var starts = _recorder.ReadLayoutStarts();
        return await OnUiThread(() =>
        {
            var shown = FindElements(costs.Keys.Concat(starts.Select(start => start.Element)).ToHashSet());
            var result = DescribeCosts(costs, typeNames, seconds, shown);
            result["layoutStarts"] = DescribeLayoutStarts(starts, typeNames, shown);
            return Json(result);
        }).ConfigureAwait(false);
    }

    internal JsonObject DescribeCosts(
        Dictionary<long, ElementCost> costs,
        Dictionary<long, string> typeNames,
        double seconds,
        Dictionary<long, (string Id, string Type)> shown)
    {
        string TypeOf(long element) => RenderingInspector.TypeOf(element, typeNames, shown);
        var total = costs.Values.Sum(cost => cost.TotalTicks);
        return new JsonObject
        {
            ["recording"] = _recorder.IsRecordingDetails,
            ["seconds"] = Round(seconds),
            ["elements"] = costs.Count,
            ["totalMs"] = Milliseconds(total),
            ["note"] = "Times exclude children. Recording every element makes layout slower than it is, so compare the shares, not the milliseconds.",
            ["byType"] = new JsonArray(costs
                .GroupBy(pair => TypeOf(pair.Key))
                .Select(group => (group.Key, Count: group.Count(), Cost: Sum(group.Select(pair => pair.Value))))
                .OrderByDescending(item => item.Cost.TotalTicks)
                .Take(MaxElements)
                .Select(item => (JsonNode)Cost(new JsonObject { ["type"] = item.Key, ["elements"] = item.Count }, item.Cost, total))
                .ToArray()),
            ["byElement"] = new JsonArray(costs
                .OrderByDescending(pair => pair.Value.TotalTicks)
                .Take(MaxElements)
                .Select(pair => (JsonNode)Cost(new JsonObject
                {
                    ["type"] = TypeOf(pair.Key),
                    ["element"] = shown.TryGetValue(pair.Key, out var known) ? known.Id : null,
                }, pair.Value, total))
                .ToArray()),
        };
    }

    /// <summary>Who invalidated a measure while no layout was waiting, and the first element that it touched.</summary>
    internal static JsonArray DescribeLayoutStarts(
        List<(LayoutOrigin Origin, long Element, int Count)> starts, Dictionary<long, string> typeNames, Dictionary<long, (string Id, string Type)> shown) =>
        new(starts
            // A list that makes its items anew starts a layout from another element each time.
            .GroupBy(start => (start.Origin, Type: TypeOf(start.Element, typeNames, shown)))
            .Select(group => (group.Key, Count: group.Sum(start => start.Count), group.First().Element))
            .OrderByDescending(item => item.Count)
            .Take(MaxLayoutStarts)
            .Select(item => (JsonNode)new JsonObject
            {
                ["by"] = item.Key.Origin.By,
                ["call"] = item.Key.Origin.Call,
                ["type"] = item.Key.Type,
                ["element"] = shown.TryGetValue(item.Element, out var known) ? known.Id : null,
                ["count"] = item.Count,
            })
            .ToArray());

    private static string TypeOf(long element, Dictionary<long, string> typeNames, Dictionary<long, (string Id, string Type)> shown) =>
        shown.TryGetValue(element, out var known) ? known.Type
            : typeNames.TryGetValue(element, out var name) ? name[(name.LastIndexOf('.') + 1)..] : "(no longer shown)";

    private HttpResponse Trace()
    {
        var (intervals, typeNames) = _recorder.ReadTrace();
        var response = new HttpResponse { Body = WriteTrace(intervals, typeNames) };
        response.Headers["Content-Disposition"] = "attachment; filename=\"openavalon-rendering.json\"";
        return response;
    }

    /// <summary>Chrome's trace event format: one complete event per interval, in microseconds.</summary>
    internal static string WriteTrace(List<TraceInterval> intervals, Dictionary<long, string> typeNames)
    {
        var start = intervals.Count == 0 ? 0 : intervals.Min(interval => interval.Start);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("displayTimeUnit", "ms");
            writer.WriteStartArray("traceEvents");
            // Viewers nest events by time, and need the outer one first when two start together.
            foreach (var interval in intervals.OrderBy(interval => interval.Start).ThenByDescending(interval => interval.End))
            {
                writer.WriteStartObject();
                if (interval.IsElement)
                {
                    var type = typeNames.TryGetValue(interval.Element, out var name) ? name[(name.LastIndexOf('.') + 1)..] : $"Element {interval.Element}";
                    writer.WriteString("name", $"{(ElementWork)interval.Kind} {type}");
                    writer.WriteString("cat", "element");
                    writer.WriteStartObject("args");
                    writer.WriteNumber("element", interval.Element);
                    writer.WriteEndObject();
                }
                else
                {
                    writer.WriteString("name", ((FrameStage)interval.Kind).ToString());
                    writer.WriteString("cat", "stage");
                }

                writer.WriteString("ph", "X");
                writer.WriteNumber("pid", Environment.ProcessId);
                writer.WriteNumber("tid", interval.Thread);
                writer.WriteNumber("ts", Math.Round(RenderingRecorder.Milliseconds(interval.Start - start) * 1000, 1));
                writer.WriteNumber("dur", Math.Round(RenderingRecorder.Milliseconds(interval.End - interval.Start) * 1000, 1));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private Task<HttpResponse> Explain(HttpRequest request)
    {
        if (!request.QueryParams.TryGetValue("element", out var id) || string.IsNullOrWhiteSpace(id))
            return Task.FromResult(HttpResponse.Error("Give the element's id from the visual tree: explain?element=<id>."));

        return OnUiThread(() =>
        {
            if (_walker is not { } walker || walker.FindElementById(id) is null || walker.ResolveElementByStableId(id) is not { } element)
                return HttpResponse.Error($"No element has the id '{id}'. Read the tree again.", 404);
            return element is Visual visual
                ? Json(ElementDrawing.Explain(visual, walker.GetStableId))
                : HttpResponse.Error($"'{id}' is a {element.GetType().Name}, which is not drawn by itself.");
        });
    }

    private Task<HttpResponse> Capture(HttpRequest request) => OnUiThread(() =>
    {
        var windows = Application.Current?.Windows.OfType<Window>().ToList() ?? [];
        var index = (int)ReadNumber(request, "window", -1, -1, int.MaxValue);
        var window = index < 0 ? Application.Current?.MainWindow ?? windows.FirstOrDefault() : windows.ElementAtOrDefault(index);
        if (window is null)
            return HttpResponse.Error("There is no such window.", 404);

        var capture = Type.GetType("System.Windows.Media.ProGPU.ProGpuWpfDiagnostics, OpenAvalon.Wpf", throwOnError: false)
            ?.GetMethod("TryCaptureContentPng", BindingFlags.Public | BindingFlags.Static);
        if (capture is null)
            return HttpResponse.Error("This OpenAvalon version cannot capture the renderer's own pixels.", 501);
        return capture.Invoke(null, [window]) is byte[] png
            ? HttpResponse.Png(png)
            : HttpResponse.Error("The renderer has no frame to capture now. The window may not have been drawn yet.", 503);
    });

    private Task<HttpResponse> OnUiThread(Func<HttpResponse> action) =>
        _onUiThread is { } run ? run(action) : Task.FromResult(action());

    /// <summary>Finds the shown elements that have these numbers. Runs on the UI thread.</summary>
    private Dictionary<long, (string Id, string Type)> FindElements(HashSet<long> wanted)
    {
        var found = new Dictionary<long, (string, string)>();
        // Internal, and missing from a trimmed application. Elements are then named by the types in their events.
        var getNumber = typeof(Visual).Assembly.GetType("MS.Utility.PerfService")
            ?.GetMethod("GetPerfElementID", BindingFlags.NonPublic | BindingFlags.Static)?.CreateDelegate<Func<object, long>>();
        if (_walker is not { } walker || getNumber is null || wanted.Count == 0)
            return found;

        var pending = new Stack<DependencyObject>(PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(source => source.Dispatcher?.CheckAccess() == true && source.RootVisual is not null)
            .Select(source => source.RootVisual));
        while (pending.TryPop(out var element))
        {
            var number = getNumber(element);
            if (wanted.Contains(number))
                found[number] = (walker.GetStableId(element), element.GetType().Name);
            for (var child = VisualTreeHelper.GetChildrenCount(element) - 1; child >= 0; child--)
                pending.Push(VisualTreeHelper.GetChild(element, child));
        }

        return found;
    }

    private JsonObject State(RenderedFrame? last)
    {
        var busy = _recorder.ReadBusy();
        var sinceLast = last is null ? (double?)null : RenderingRecorder.Milliseconds(Stopwatch.GetTimestamp() - last.PresentedAt);
        var state = busy is { } work && work.Milliseconds > BusyMilliseconds ? "busy"
            : sinceLast is null or > IdleMilliseconds ? "idle"
            : "drawing";
        return new JsonObject
        {
            ["state"] = state,
            ["busyStage"] = state == "busy" ? StageName(busy!.Value.Stage) : null,
            ["busyMs"] = state == "busy" ? Round(busy!.Value.Milliseconds) : null,
            ["sinceLastFrameMs"] = sinceLast is { } value ? Round(value) : null,
            ["recordingDetails"] = _recorder.IsRecordingDetails,
            // Without WPF's own events the times of layout, animation and other work are unknown, not zero.
            ["hasWpfStages"] = RenderingRecorder.HasWpfEvents,
            // The same for rendering and presenting, when the native MIL does them on its own thread.
            ["hasRendererStages"] = RenderingRecorder.HasRendererStages,
        };
    }

    // "findChanges" becomes "find changes".
    private static string StageWords(string name)
        => string.Concat(name.Select(character => char.IsUpper(character) ? " " + char.ToLowerInvariant(character) : character.ToString()));

    private static string Describe(JsonObject state, FrameVerdict verdict)
    {
        var text = (string?)state["state"] switch
        {
            "busy" => $"The UI thread has been busy for {state["busyMs"]!.GetValue<double>():0} ms without presenting a frame " +
                $"(now: {StageWords((string)state["busyStage"]!)}).",
            "idle" => "Idle: nothing changes, so nothing is drawn. This is normal for WPF.",
            _ => verdict.Text,
        };
        if (!(bool)state["hasWpfStages"]!)
            text += " Layout, animation and other UI work are not available on this platform.";
        if (!(bool)state["hasRendererStages"]!)
            text += " Only the UI thread's work is timed: the native renderer of Windows draws on its own thread and does not report its time.";
        return text;
    }

    private static ElementCost Sum(IEnumerable<ElementCost> costs)
    {
        var sum = new ElementCost();
        foreach (var cost in costs)
        {
            for (var work = 0; work < sum.Ticks.Length; work++)
            {
                sum.Ticks[work] += cost.Ticks[work];
                sum.Counts[work] += cost.Counts[work];
            }
        }

        return sum;
    }

    private static JsonObject Cost(JsonObject item, ElementCost cost, long total)
    {
        item["totalMs"] = Milliseconds(cost.TotalTicks);
        item["share"] = total == 0 ? 0 : Math.Round(cost.TotalTicks / (double)total, 3);
        foreach (var work in Enum.GetValues<ElementWork>())
        {
            var name = JsonNamingPolicy.CamelCase.ConvertName(work.ToString());
            item[name + "Ms"] = Milliseconds(cost.Ticks[(int)work]);
            item[name + "Count"] = cost.Counts[(int)work];
        }

        return item;
    }

    internal static string StageName(FrameStage stage) => JsonNamingPolicy.CamelCase.ConvertName(stage.ToString());

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(value => (JsonNode?)value).ToArray());

    /// <summary>The budget that the reader asks for, or null for the refresh of each frame's display.</summary>
    private static long? ReadBudget(HttpRequest request) =>
        ReadNumber(request, "budget", 0, 1, 1000) is > 0 and var budget ? (long)(budget * Stopwatch.Frequency / 1000) : null;

    private static double ReadNumber(HttpRequest request, string name, double fallback, double minimum, double maximum) =>
        request.QueryParams.TryGetValue(name, out var text) && double.TryParse(text, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? Math.Clamp(value, minimum, maximum)
            : fallback;

    private static double Milliseconds(long ticks) => Round(RenderingRecorder.Milliseconds(ticks));

    private static double Round(double value) => Math.Round(value, 2);

    private static HttpResponse Json(JsonObject body) => new() { Body = body.ToJsonString() };
}
