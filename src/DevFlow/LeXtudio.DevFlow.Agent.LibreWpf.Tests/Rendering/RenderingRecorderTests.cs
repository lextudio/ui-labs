using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using LeXtudio.DevFlow.Agent.Wpf.Rendering;
using Microsoft.Maui.DevFlow.Agent.Core;
using Xunit;

namespace LeXtudio.DevFlow.Agent.LibreWpf.Tests.Rendering;

public sealed class RenderingRecorderTests : IDisposable
{
    private readonly RenderingRecorder _recorder;
    private TimeSpan _gcPause, _gcPausePerFrame;
    private readonly RenderingInspector _inspector;

    public RenderingRecorderTests()
    {
        _recorder = new(() => _gcPause += _gcPausePerFrame);
        _inspector = new RenderingInspector(_recorder);
    }

    public void Dispose() => _recorder.Dispose();

    [Fact]
    public void ReadsThatStopAtTheLimitContinueWithTheNextFrame()
    {
        Present(5);
        Assert.Equal([1, 2], Sequences(after: 0, limit: 2));
        Assert.Equal([3, 4], Sequences(after: 2, limit: 2));
        Assert.Equal([5], Sequences(after: 4, limit: 2));
        Assert.Empty(Sequences(after: 5, limit: 2));
        Assert.Equal([4, 5], Sequences(after: null, limit: 2));

        // From an earlier run of the application.
        Assert.Equal([1, 2], Sequences(after: 900, limit: 2));
    }

    [Fact]
    public void AReaderThatFallsBehindIsToldHowManyFramesItMissed()
    {
        Present(RenderingRecorder.FrameCapacity + 10);
        var (frames, missed) = _recorder.ReadFrames(3, 1);
        Assert.Equal(7, missed);
        Assert.Equal(11, Assert.Single(frames).Sequence);
    }

    [Fact]
    public void FramesRouteReturnsTheLastSequenceThatItReallySent()
    {
        Present(5);
        var body = Body(_inspector.Frames(Request(("after", "0"), ("limit", "2"))));
        Assert.Equal(2, (long)body["last"]!);
        Assert.Equal(body["stages"]!.AsArray().Count, body["frames"]![0]!["stageMs"]!.AsArray().Count);
        Assert.Equal("measure", (string)body["stages"]![(int)FrameStage.Measure]!);

        var frames = _recorder.ReadFrames(0, 2).Frames;
        Assert.Equal([0, 10], frames.Select(frame => frame.IntervalTicks));

        body = Body(_inspector.Frames(Request(("after", "5"))));
        Assert.Equal(5, (long)body["last"]!);
    }

    [Fact]
    public void SummaryIsIdleWithoutFrames()
    {
        var body = Body(_inspector.Summary(Request()));
        Assert.Equal("idle", (string)body["state"]!);
        Assert.StartsWith("Idle", (string)body["verdict"]!);
        Assert.Null(body["longestMs"]);
        Assert.Equal(0, (double)body["framesPerSecond"]!);
    }

    [Fact]
    public void SummaryNamesLayoutWhenLayoutMakesFramesSlow()
    {
        var now = Stopwatch.GetTimestamp();
        var ms = Stopwatch.Frequency / 1000;
        _recorder.Touch();
        for (var frame = 0; frame < 5; frame++)
        {
            var start = now + frame * 60 * ms;
            _recorder.Record(7001, 0, "[1]", start);
            _recorder.Record(7010, 0, "[1]", start + ms);
            _recorder.Record(7012, 0, "[1]", start + 50 * ms);
            _recorder.Record(7002, 0, "[]", start + 51 * ms);
            _recorder.Record(11034, 3, null, start + 52 * ms);
            _recorder.Record(11035, 3, null, start + 53 * ms);
        }

        var body = Body(_inspector.Summary(Request()));
        Assert.Equal("layout", (string)body["cause"]!);
        Assert.Equal(5, (int)body["overBudget"]!);
        Assert.Equal(49, (double)body["averageStageMs"]!["arrange"]!, 0.1);

        body = Body(_inspector.Summary(Request(("budget", "100"))));
        Assert.Equal("none", (string)body["cause"]!);
    }

    [Fact]
    public void TheBudgetIsOneRefreshOfTheDisplay()
    {
        // 9 ms of work: fine at 60 Hz, too slow at 120 Hz.
        PresentAt(120, refreshes: [1, 3, 5, 7, 9, 11], workMilliseconds: 9);
        var body = Body(_inspector.Summary(Request()));
        Assert.Equal((120, 8.33), ((double)body["displayHz"]!, (double)body["budgetMs"]!));
        Assert.Equal(6, (int)body["overBudget"]!);
        Assert.Equal((5, 0), ((int)body["missedRefreshes"]!, (int)body["missedWithinBudget"]!));
        Assert.Equal("present", (string)body["cause"]!);

        body = Body(_inspector.Summary(Request(("budget", "16.7"))));
        Assert.Equal((16.7, 0), ((double)body["budgetMs"]!, (int)body["overBudget"]!));
    }

    [Fact]
    public void FramesThatAreLateWithoutWorkAreNotCalledFine()
    {
        PresentAt(120, refreshes: [1, 3, 5, 7, 9, 11], workMilliseconds: 1);
        var body = Body(_inspector.Summary(Request()));
        Assert.Equal((0, 5), ((int)body["overBudget"]!, (int)body["missedWithinBudget"]!));
        Assert.Equal("late", (string)body["cause"]!);
        Assert.Equal([0, 1, 1, 1, 1, 1], Body(_inspector.Frames(Request()))["frames"]!.AsArray().Select(frame => (int)frame!["missedRefreshes"]!));
    }

    [Theory]
    [InlineData(1, "late")]
    [InlineData(8, "garbageCollection")]
    public void PausesOfTheGarbageCollectorExplainLateFrames(int pauseMilliseconds, string cause)
    {
        _gcPausePerFrame = TimeSpan.FromMilliseconds(pauseMilliseconds);
        PresentAt(120, refreshes: [1, 3, 5, 7, 9, 11], workMilliseconds: 1);
        var body = Body(_inspector.Summary(Request()));
        Assert.Equal(cause, (string)body["cause"]!);
        Assert.Equal(5 * pauseMilliseconds, (double)body["gcPauseMs"]!, 0.1);
        Assert.Equal(pauseMilliseconds, (double)Body(_inspector.Frames(Request()))["frames"]![1]!["gcPauseMs"]!, 0.1);
    }

    [Theory]
    [InlineData(12, 1, "present")]
    [InlineData(9, 1, "present")] // They would fit, but the pause is a small part of them.
    [InlineData(12, 5, "garbageCollection")] // Without the pauses the frames would fit.
    [InlineData(100, 30, "present")]
    [InlineData(100, 50, "garbageCollection")]
    public void PausesOfTheGarbageCollectorExplainSlowFrames(int workMilliseconds, int pauseMilliseconds, string cause)
    {
        _gcPausePerFrame = TimeSpan.FromMilliseconds(pauseMilliseconds);
        PresentAt(120, refreshes: [1, 3, 5, 7, 9, 11], workMilliseconds);
        Assert.Equal(cause, (string)Body(_inspector.Summary(Request()))["cause"]!);
    }

    [Fact]
    public void LayoutsAreCountedByTheCodeThatStartedThem()
    {
        var width = new LayoutOrigin("MainWindow.OnTick", "FrameworkElement.Width");
        _recorder.AddLayoutStart(width, 1);
        _recorder.AddLayoutStart(width, 2);
        _recorder.AddLayoutStart(width, 2);
        _recorder.AddLayoutStart(new("An animation", null), 1);
        var starts = RenderingInspector.DescribeLayoutStarts(_recorder.ReadLayoutStarts(),
            new() { [1] = "System.Windows.Controls.Border", [2] = "System.Windows.Controls.Border" }, new() { [2] = ("e7", "Border") });
        Assert.Equal(2, starts.Count);
        Assert.Equal(("MainWindow.OnTick", "FrameworkElement.Width", "Border", "e7", 3),
            ((string)starts[0]!["by"]!, (string)starts[0]!["call"]!, (string)starts[0]!["type"]!, (string)starts[0]!["element"]!, (int)starts[0]!["count"]!));
        Assert.Null(starts[1]!["call"]);
    }

    [Fact]
    public void TheOriginIsTheApplicationsMethodAndWhatItCalled()
    {
        var measure = Method(typeof(UIElement), "InvalidateMeasure");
        var width = typeof(FrameworkElement).GetProperty("Width")!.SetMethod!;
        var mine = Method(typeof(RenderingRecorderTests), nameof(TheOriginIsTheApplicationsMethodAndWhatItCalled));
        var dispatcher = Method(typeof(System.Windows.Threading.Dispatcher), "PushFrame");
        Assert.Equal(new("RenderingRecorderTests." + mine.Name, "FrameworkElement.Width"), LayoutOrigin.Of([measure, width, mine]));

        // Main is below the message loop, so it did not start this layout.
        Assert.Equal(new("WPF itself", null), LayoutOrigin.Of([measure, dispatcher, mine]));

        // A layout pass that is running already, even when the application asked for it.
        var childChanged = typeof(UIElement).GetMethod("OnChildDesiredSizeChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Null(LayoutOrigin.Of([measure, childChanged, Method(typeof(UIElement), "Measure"), mine]));
        Assert.Null(LayoutOrigin.Of([measure, Method(typeof(UIElement), "Measure"), mine]));

        Func<MethodBase> lambda = () => MethodBase.GetCurrentMethod()!;
        Assert.Equal("RenderingRecorderTests." + mine.Name, LayoutOrigin.Of([lambda()])!.Value.By);

        static MethodBase Method(Type type, string name) => type.GetMethods().First(method => method.Name == name);
    }

    [Fact]
    public void AnUnknownDisplayHasNoMissedRefreshes()
    {
        Present(5);
        var body = Body(_inspector.Summary(Request()));
        Assert.Null(body["displayHz"]);
        Assert.Null(body["missedRefreshes"]);
        Assert.Equal(16.67, (double)body["budgetMs"]!);
    }

    [Fact]
    public void AGapCountsOnlyWhileAnAnimationWantsTheNextFrame()
    {
        var clock = new RefreshClock();
        var period = Stopwatch.Frequency / 120;
        (int, bool) Present(long refresh, long window = 1, long display = 7) => clock.Present(window, display, period, refresh, refresh * period);

        // At rest, as after a key press: nothing is animated.
        clock.Schedule(-1);
        Assert.Equal((0, false), Present(10));
        Assert.Equal((0, false), Present(50));

        clock.Schedule(8.3);
        Assert.Equal((0, false), Present(90));
        Assert.Equal((0, false), Present(91));
        Assert.Equal((3, false), Present(95));
        Assert.Equal((0, true), Present(95));

        // Until its last pass without anything to draw the window rested. A pass of another window says nothing.
        clock.Skip(1, 96 * period);
        clock.Skip(1, 97 * period);
        clock.Skip(2, 98 * period);
        Assert.Equal((1, false), Present(99));
        clock.Skip(1, 149 * period);
        Assert.Equal((0, false), Present(150));

        // Another display counts its own refreshes.
        Assert.Equal((0, false), Present(5, display: 8));

        // An animation at 30 frames per second asks for a longer wait.
        clock.Schedule(33.3);
        Assert.Equal((0, false), Present(6, display: 8));
        Assert.Equal((0, false), Present(10, display: 8));

        // The old fixed step is what a display without pacing gets. It is still an animation.
        clock.Schedule(10);
        Present(11, display: 8);
        Assert.Equal((1, false), Present(13, display: 8));
    }

    [Fact]
    public void TwoWindowsDoNotAddUpToOneRate()
    {
        var frames = Enumerable.Range(0, 180).Select(i => new RenderedFrame(i, i % 3 == 0 ? 1 : 2, 0, new long[RenderedFrame.StageCount]));
        Assert.Equal(60, RenderedFrameStats.PresentedPerSecond(frames, 2));
        Assert.Equal(0, RenderedFrameStats.PresentedPerSecond([], 2));
    }

    [Fact]
    public void AFrameOfTheNativeRendererIsTheUiWorkBeforeItsCommit()
    {
        _recorder.Touch();
        var ms = Stopwatch.Frequency / 1000;
        var now = Stopwatch.GetTimestamp();
        CommitToMil(now);
        // Work for the next frame starts before the answer, which comes later than the idle gap that forgets finished work.
        _recorder.Record(12001, 0, "[]", now + 10 * ms);
        _recorder.Record(12002, 0, "[]", now + 13 * ms);
        _recorder.Record(11061, 0, "[5550,3]", now + 30 * ms);
        CommitToMil(now + 31 * ms);
        _recorder.Record(11061, 0, "[5560,3]", now + 47 * ms);

        var frames = _recorder.ReadFrames(null, 10).Frames;
        Assert.Equal(2, frames.Count);
        var first = frames[0].StageTicks;
        Assert.Equal((1 * ms, 2 * ms, 4 * ms), (first[(int)FrameStage.OtherWork], first[(int)FrameStage.FindChanges], first[(int)FrameStage.Replay]));
        Assert.Equal(0, first[(int)FrameStage.Render] + first[(int)FrameStage.Present] + first[(int)FrameStage.WaitForSurface]);
        var second = frames[1].StageTicks;
        Assert.Equal((4 * ms, 2 * ms, 4 * ms), (second[(int)FrameStage.OtherWork], second[(int)FrameStage.FindChanges], second[(int)FrameStage.Replay]));
        Assert.Equal((now + 30 * ms, 17 * ms), (frames[0].PresentedAt, frames[1].IntervalTicks));
        Assert.All(frames, frame => Assert.True(frame.Target < 0));
    }

    [Theory]
    [InlineData(29, 30, 31, 32, 11)] // Work 18 ms after the last: the thread waited for the answer, it did not rest.
    [InlineData(12, 34, 30, 35, 32)] // The answer comes inside a callback, which keeps all of its time.
    [InlineData(11, 11, 12, 40, 7)] // A real rest after the answer.
    public void WorkDuringTheWaitForTheAnswerStaysWithTheNextFrame(int begin, int end, int answer, int next, int expected)
    {
        _recorder.Touch();
        var ms = Stopwatch.Frequency / 1000;
        var now = Stopwatch.GetTimestamp();
        CommitToMil(now);
        List<(int At, int Id, string Arguments)> events =
            [(8, 12001, "[]"), (11, 12002, "[]"), (begin, 12001, "[]"), (end, 12002, "[]"), (answer, 11061, "[5550,3]")];
        foreach (var (at, id, arguments) in events.OrderBy(item => item.At))
            _recorder.Record(id, 0, arguments, now + at * ms);
        CommitToMil(now + next * ms);
        _recorder.Record(11061, 0, "[5560,3]", now + (next + 8) * ms);

        Assert.Equal(expected * ms, _recorder.ReadFrames(null, 10).Frames[1].WorkTicks);
    }

    [Fact]
    public void ACommitThatTheNativeRendererDidNotPresentIsNoFrame()
    {
        _recorder.Touch();
        var ms = Stopwatch.Frequency / 1000;
        var now = Stopwatch.GetTimestamp();
        _recorder.Record(11061, 0, "[5550,3]", now); // The commit was before the recording.
        CommitToMil(now + ms);
        _recorder.Record(11061, 0, "[5550,1]", now + 9 * ms);
        CommitToMil(now + 10 * ms);
        _recorder.Record(11061, 0, "[5560,3]", now + 18 * ms);

        Assert.Equal(7 * ms, Assert.Single(_recorder.ReadFrames(null, 10).Frames).WorkTicks);
    }

    [Fact]
    public void CommitsToTheNativeRendererAreIgnoredWhenTheManagedOneDraws()
    {
        using var wpf = new EventSource(RenderingRecorder.WpfSource, EventSourceSettings.EtwSelfDescribingEventFormat);
        _recorder.Touch();
        Write(wpf, 11060, "[1]");
        Write(wpf, 11061, "[5550,3]");
        Assert.Single(_recorder.ReadFrames(null, 10).Frames);
        AssertRendererStages(!OperatingSystem.IsWindows());

        using var composition = new EventSource(RenderingRecorder.CompositionSource, EventSourceSettings.EtwSelfDescribingEventFormat);
        Write(wpf, 11060, "[2]");
        Write(wpf, 11061, "[5560,3]");
        Assert.Single(_recorder.ReadFrames(null, 10).Frames);
        AssertRendererStages(true);

        void AssertRendererStages(bool expected)
        {
            Assert.Equal(expected, RenderingRecorder.HasRendererStages);
            Assert.Equal(expected, (bool)Body(_inspector.Frames(Request()))["hasRendererStages"]!);
            var summary = Body(_inspector.Summary(Request()));
            Assert.Equal(expected, (bool)summary["hasRendererStages"]!);
            Assert.Equal(!expected, ((string)summary["verdict"]!).Contains("Only the UI thread's work is timed"));
        }
    }

    [Theory]
    [InlineData("[123456,3]", 3)]
    [InlineData("[123456, 1]", 1)]
    [InlineData("[-1,0]", 0)]
    [InlineData("[123456]", null)]
    [InlineData("[1,2,3]", null)]
    [InlineData("[]", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ReadsThePresentationResultFromTheArguments(string? arguments, int? expected) =>
        Assert.Equal(expected, (int?)RenderingRecorder.ReadSecondNumber(arguments));

    [Fact]
    public void ReadsRealEventsAndRaisesAndLowersTheirLevel()
    {
        // The WPF of the test host is older than its trace source, so this stands in for it.
        using var source = new EventSource(RenderingRecorder.WpfSource, EventSourceSettings.EtwSelfDescribingEventFormat);
        Assert.False(source.IsEnabled());

        _recorder.Touch();
        Assert.True(source.IsEnabled(EventLevel.Informational, (EventKeywords)0x100));
        Assert.False(source.IsEnabled(EventLevel.Verbose, (EventKeywords)0x100));

        _recorder.StartDetails(TimeSpan.FromMinutes(1));
        Assert.True(source.IsEnabled(EventLevel.Verbose, (EventKeywords)0x100));
        Write(source, 11, "[42,\"System.Windows.Controls.TextBlock\",\"\",7]");
        Write(source, 7013, "[42,0,0,100,26.5]");
        Write(source, 7014, "[42,0,0,100,26.5]");

        _recorder.StopDetails();
        Assert.True(source.IsEnabled(EventLevel.Informational, (EventKeywords)0x100));
        Assert.False(source.IsEnabled(EventLevel.Verbose, (EventKeywords)0x100));
        Write(source, 7013, "[42,0,0,100,26.5]");
        Write(source, 7014, "[42,0,0,100,26.5]");

        var (costs, typeNames, seconds) = _recorder.ReadDetails();
        Assert.Equal(1, Assert.Single(costs).Value.Counts[(int)ElementWork.Arrange]);
        Assert.InRange(seconds, 0, 30);

        var body = _inspector.DescribeCosts(costs, typeNames, seconds, new() { [42] = ("title", "TextBlock") });
        Assert.Equal("TextBlock", (string)body["byType"]![0]!["type"]!);
        Assert.Equal("title", (string)body["byElement"]![0]!["element"]!);
        Assert.Equal(1, (int)body["byElement"]![0]!["arrangeCount"]!);

        // An element that is gone keeps the type from its event and has no id to select.
        body = _inspector.DescribeCosts(costs, typeNames, seconds, new());
        Assert.Equal("TextBlock", (string)body["byElement"]![0]!["type"]!);
        Assert.Null(body["byElement"]![0]!["element"]);
    }

    [Fact]
    public void TheTraceHasOneCompleteEventForEachIntervalWithTheOuterOneFirst()
    {
        var ms = Stopwatch.Frequency / 1000;
        var text = RenderingInspector.WriteTrace(
            [
                new((byte)ElementWork.Arrange, true, 1, 42, 10 * ms, 12 * ms),
                new((byte)FrameStage.Arrange, false, 1, 0, 10 * ms, 15 * ms),
            ],
            new() { [42] = "System.Windows.Controls.TextBlock" });

        using var trace = JsonDocument.Parse(text);
        var events = trace.RootElement.GetProperty("traceEvents");
        Assert.Equal(["Arrange", "Arrange TextBlock"], events.EnumerateArray().Select(e => e.GetProperty("name").GetString()));
        Assert.Equal((0, 5000), (events[0].GetProperty("ts").GetDouble(), events[0].GetProperty("dur").GetDouble()));
        Assert.All(events.EnumerateArray(), e => Assert.Equal("X", e.GetProperty("ph").GetString()));
    }

    [Theory]
    [InlineData("[42,100]", 42)]
    [InlineData("[42]", 42)]
    [InlineData("[]", null)]
    [InlineData("[\"a\"]", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ReadsTheElementFromTheArguments(string? arguments, int? expected) =>
        Assert.Equal(expected, (int?)RenderingRecorder.ReadElement(arguments));

    private void PresentAt(int hertz, long[] refreshes, double workMilliseconds)
    {
        _recorder.Touch();
        var period = Stopwatch.Frequency / hertz;
        var work = (long)(workMilliseconds * Stopwatch.Frequency / 1000);
        var now = Stopwatch.GetTimestamp();
        foreach (var refresh in refreshes)
        {
            _recorder.Record(11062, 0, "[8.3]", now + refresh * period);
            _recorder.Record(11034, 1, null, now + refresh * period);
            _recorder.Record(11035, 1, null, now + refresh * period + work);
            _recorder.RecordRefresh(1, 7, period, refresh, now + refresh * period + work);
        }
    }

    /// <summary>A callback with 1 ms of its own work, 2 ms of Precompute and 4 ms of Compile, which commits at its end.</summary>
    private void CommitToMil(long start)
    {
        var ms = Stopwatch.Frequency / 1000;
        _recorder.Record(12001, 0, "[]", start);
        _recorder.Record(11055, 0, "[1]", start + ms);
        _recorder.Record(11056, 0, "[]", start + 3 * ms);
        _recorder.Record(11057, 0, "[1]", start + 3 * ms);
        _recorder.Record(11058, 0, "[]", start + 7 * ms);
        _recorder.Record(11060, 0, "[1]", start + 7 * ms);
        _recorder.Record(12002, 0, "[]", start + 7 * ms);
    }

    private void Present(int count)
    {
        _recorder.Touch();
        for (var time = 1; time <= count; time++)
        {
            _recorder.Record(11034, 1, null, time * 10);
            _recorder.Record(11035, 1, null, time * 10 + 1);
        }
    }

    private IEnumerable<long> Sequences(long? after, int limit) =>
        _recorder.ReadFrames(after, limit).Frames.Select(frame => frame.Sequence);

    private static HttpRequest Request(params (string Name, string Value)[] query) =>
        new() { QueryParams = query.ToDictionary(item => item.Name, item => item.Value) };

    private static JsonObject Body(HttpResponse response) => JsonNode.Parse(response.Body!)!.AsObject();

    [EventData]
    private sealed class Payload
    {
        public int Id { get; set; }
        public string Arguments { get; set; } = "";
    }

    private static void Write(EventSource source, int id, string arguments)
    {
        var level = id is 11 or 7013 or 7014 ? EventLevel.Verbose : EventLevel.Informational;
        source.Write("event", new EventSourceOptions { Level = level, Keywords = (EventKeywords)0x101 }, new Payload { Id = id, Arguments = arguments });
    }
}
