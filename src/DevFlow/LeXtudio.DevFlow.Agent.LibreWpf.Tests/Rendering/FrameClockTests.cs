using LeXtudio.DevFlow.Agent.Wpf.Rendering;
using Xunit;

namespace LeXtudio.DevFlow.Agent.LibreWpf.Tests.Rendering;

public sealed class FrameClockTests
{
    private const long IdleGap = 1000;

    private readonly List<(long Target, long Time, long[] Ticks)> _frames = new();
    private readonly FrameClock _clock;

    public FrameClockTests() => _clock = new FrameClock(IdleGap, (target, time, ticks) => _frames.Add((target, time, ticks)));

    [Fact]
    public void NestedStagesAreSubtractedAndTheGapBeforeRenderIsTheWaitForASurface()
    {
        _clock.Begin(FrameStage.OtherWork, 100);
        _clock.Begin(FrameStage.Layout, 110);
        _clock.Begin(FrameStage.Measure, 112);
        _clock.End(FrameStage.Measure, 120);
        _clock.Begin(FrameStage.Arrange, 121);
        _clock.End(FrameStage.Arrange, 200);
        _clock.End(FrameStage.Layout, 203);
        _clock.End(FrameStage.OtherWork, 210);
        PresentFrame(300);

        var frame = Assert.Single(_frames);
        Assert.Equal(7, frame.Target);
        Assert.Equal([17, 0, 6, 8, 79, 2, 3, 40, 5, 1], frame.Ticks);
    }

    [Fact]
    public void IdleTimeAndWorkBeforeALongRestAreNotPartOfTheFrame()
    {
        Work(100, 150);
        Work(5000, 5010); // After a rest: the first callback did not delay what follows.
        PresentFrame(5500);
        Assert.Equal(10, _frames[0].Ticks[(int)FrameStage.OtherWork]);
    }

    [Fact]
    public void PassesThatFoundNothingToDrawDoNotPileUpInTheNextFrame()
    {
        for (var time = 0; time < 10_000; time += 500)
        {
            Work(time, time + 50);
            _clock.Begin(FrameStage.FindChanges, time + 60);
            _clock.End(FrameStage.FindChanges, time + 70);
        }

        Work(10_000, 10_020);
        PresentFrame(10_100);
        Assert.Equal(20, _frames[0].Ticks[(int)FrameStage.OtherWork]);
        Assert.Equal(2, _frames[0].Ticks[(int)FrameStage.FindChanges]);
    }

    [Fact]
    public void ACallbackThatRunsItsOwnMessageLoopRestsBetweenItsFrames()
    {
        _clock.Begin(FrameStage.OtherWork, 0); // ShowDialog
        for (var time = 1000; time <= 3000; time += 1000)
        {
            Work(time, time + 10);
            Assert.Equal(0, _clock.BusySince);
            PresentFrame(time + 100);
        }

        Assert.Equal([10, 10, 10], _frames.Select(frame => frame.Ticks[(int)FrameStage.OtherWork]));
        _clock.End(FrameStage.OtherWork, 4000);
        PresentFrame(4100);
        Assert.Equal(0, _frames[3].Ticks[(int)FrameStage.OtherWork]);
    }

    [Fact]
    public void AStageThatLostItsEndEventStopsAtThePresent()
    {
        _clock.Begin(FrameStage.Arrange, 0);
        PresentFrame(100);
        Assert.Equal(0, _clock.BusySince);
        PresentFrame(200);
        Assert.Equal(0, _frames[1].Ticks[(int)FrameStage.Arrange]);
        _clock.End(FrameStage.Arrange, 300); // Late, and ignored.
        Assert.Equal(2, _frames.Count);
    }

    [Fact]
    public void AnUnfinishedStageShowsThatTheThreadIsBusy()
    {
        Assert.Equal(0, _clock.BusySince);
        _clock.Begin(FrameStage.OtherWork, 50);
        _clock.Begin(FrameStage.Measure, 60);
        Assert.Equal((50, FrameStage.Measure), (_clock.BusySince, _clock.BusyStage));
        _clock.End(FrameStage.Measure, 70);
        Assert.Equal((50, FrameStage.OtherWork), (_clock.BusySince, _clock.BusyStage));
        _clock.End(FrameStage.OtherWork, 80);
        Assert.Equal(0, _clock.BusySince);
    }

    [Fact]
    public void ElementTimesExcludeTheirChildren()
    {
        var ended = new List<(ElementWork, long, long)>();
        var clock = new ElementClock((work, element, _, _, self) => ended.Add((work, element, self)));
        clock.Begin(ElementWork.Arrange, 1, 0);
        clock.Begin(ElementWork.Arrange, 2, 10);
        clock.Begin(ElementWork.OnRender, 2, 12);
        clock.End(ElementWork.OnRender, 2, 15);
        clock.End(ElementWork.Arrange, 2, 30);
        clock.End(ElementWork.Measure, 9, 31); // Began before the recording.
        clock.End(ElementWork.Arrange, 1, 50);
        Assert.Equal([(ElementWork.OnRender, 2, 3), (ElementWork.Arrange, 2, 17), (ElementWork.Arrange, 1, 30)], ended);
    }

    [Fact]
    public void TheVerdictNamesOneCauseOrTheTwoLargest()
    {
        Assert.Equal("none", FrameVerdict.Of([], 100).Cause);
        Assert.Equal("none", FrameVerdict.Of([Frame(measure: 60, render: 30)], 100).Cause);

        // Fast frames do not count, however large a stage is in them.
        var layout = FrameVerdict.Of([Frame(measure: 40, arrange: 90, render: 20), Frame(render: 99)], 100);
        Assert.Equal(("layout", 1, 2), (layout.Cause, layout.OverBudget, layout.Frames));

        var mixed = FrameVerdict.Of([Frame(measure: 38, render: 36, replay: 30, other: 20)], 100);
        Assert.Equal("mixed", mixed.Cause);
        Assert.Contains("layout", mixed.Text);
        Assert.Contains("rendering", mixed.Text);
    }

    private void Work(long start, long end)
    {
        _clock.Begin(FrameStage.OtherWork, start);
        _clock.End(FrameStage.OtherWork, end);
    }

    private void PresentFrame(long time)
    {
        _clock.Begin(FrameStage.FindChanges, time);
        _clock.End(FrameStage.FindChanges, time + 2);
        _clock.Begin(FrameStage.Replay, time + 2);
        _clock.End(FrameStage.Replay, time + 5);
        _clock.Begin(FrameStage.Render, time + 45);
        _clock.End(FrameStage.Render, time + 50);
        _clock.Begin(FrameStage.Present, time + 50);
        _clock.End(FrameStage.Present, time + 51, target: 7);
    }

    private static RenderedFrame Frame(long measure = 0, long arrange = 0, long render = 0, long replay = 0, long other = 0)
    {
        var ticks = new long[RenderedFrame.StageCount];
        ticks[(int)FrameStage.Measure] = measure;
        ticks[(int)FrameStage.Arrange] = arrange;
        ticks[(int)FrameStage.Render] = render;
        ticks[(int)FrameStage.Replay] = replay;
        ticks[(int)FrameStage.OtherWork] = other;
        return new RenderedFrame(1, 0, 0, ticks);
    }
}
