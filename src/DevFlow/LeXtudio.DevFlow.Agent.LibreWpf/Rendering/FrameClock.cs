namespace LeXtudio.DevFlow.Agent.Wpf.Rendering;

/// <summary>The parts of a frame. The order is the order of the numbers in every route and of the bars in the Inspector.</summary>
internal enum FrameStage
{
    /// <summary>A dispatcher callback, without the stages inside it.</summary>
    OtherWork,
    Animation,
    /// <summary>A layout pass outside its measure and arrange passes: SizeChanged and LayoutUpdated handlers.</summary>
    Layout,
    Measure,
    Arrange,
    /// <summary>Looking for WPF visuals that changed.</summary>
    FindChanges,
    /// <summary>Turning changed visuals into renderer commands.</summary>
    Replay,
    /// <summary>Between Replay and Render: the window has no free surface to draw into.</summary>
    WaitForSurface,
    Render,
    Present,
}

/// <summary>One presented frame. <see cref="StageTicks"/> is indexed by <see cref="FrameStage"/> and adds up to the frame's work.</summary>
internal sealed record RenderedFrame(long Sequence, long Target, long PresentedAt, long[] StageTicks)
{
    public static readonly int StageCount = Enum.GetValues<FrameStage>().Length;

    public long WorkTicks { get; } = StageTicks.Sum();

    /// <summary>Time since the window's previous present, or 0 for its first. Longer than the work when the thread rested.</summary>
    public long IntervalTicks { get; init; }
}

/// <summary>
/// Joins the begin and end events of one UI thread into frames. A frame is the work since the previous present, up to and
/// including its own present. Nested stages are subtracted from the ones around them, and idle time is not counted.
/// </summary>
/// <remarks>Times are <see cref="System.Diagnostics.Stopwatch"/> ticks. One thread writes; others may read <see cref="BusySince"/>.</remarks>
internal sealed class FrameClock(
    long idleGapTicks,
    Action<long, long, long[]> framePresented,
    Action<FrameStage, long, long>? stageEnded = null)
{
    // Pumping: a callback that runs a message loop of its own, such as ShowDialog. It rests while that loop has nothing to do.
    private readonly List<(FrameStage Stage, long Start, bool Pumping)> _open = new();
    private long[] _ticks = new long[RenderedFrame.StageCount];
    private long _last;
    private FrameStage? _lastClosed;
    private long _busySince;
    private int _busyStage;

    /// <summary>When the work now running began, or 0 when the thread is idle.</summary>
    public long BusySince => Volatile.Read(ref _busySince);

    public FrameStage BusyStage => (FrameStage)Volatile.Read(ref _busyStage);

    public void Begin(FrameStage stage, long time)
    {
        var elapsed = time - _last;
        // A callback inside a callback comes from a message loop that the outer one runs.
        if (stage == FrameStage.OtherWork && _open is [.., (FrameStage.OtherWork, _, false) outer])
            _open[^1] = outer with { Pumping = true };
        var resting = _open is [] or [.., { Pumping: true }];

        if (stage == FrameStage.Render && _lastClosed is (FrameStage.Replay or FrameStage.FindChanges))
            _ticks[(int)FrameStage.WaitForSurface] += elapsed;
        else if (_lastClosed == FrameStage.FindChanges && stage is not (FrameStage.Replay or FrameStage.FindChanges))
            Array.Clear(_ticks); // The previous pass found nothing to draw, so its work belongs to no frame.
        else if (!resting)
            _ticks[(int)_open[^1].Stage] += elapsed;
        else if (elapsed > idleGapTicks)
            Array.Clear(_ticks); // Work that the thread finished and then rested from did not delay the next frame.

        _open.Add((stage, time, false));
        _last = time;
        _lastClosed = null;
        Volatile.Write(ref _busyStage, (int)stage);
        if (resting)
            Volatile.Write(ref _busySince, time);
    }

    public void End(FrameStage stage, long time, long target = 0)
    {
        var index = _open.FindLastIndex(open => open.Stage == stage);
        if (index < 0)
            return; // Recording started in the middle of this stage, or an abort event already ended it.

        if (!_open[^1].Pumping)
            _ticks[(int)_open[^1].Stage] += time - _last;
        // Stages above it lost their own end event to an exception.
        var start = _open[index].Start;
        _open.RemoveRange(index, _open.Count - index);
        if (stage == FrameStage.Present)
            _open.RemoveAll(open => open.Stage != FrameStage.OtherWork); // So did these: a present ends every other stage.
        _last = time;
        _lastClosed = stage;
        if (_open is [] or [.., { Pumping: true }])
            Volatile.Write(ref _busySince, 0);
        else
            Volatile.Write(ref _busyStage, (int)_open[^1].Stage);

        stageEnded?.Invoke(stage, start, time);
        if (stage != FrameStage.Present)
            return;

        var ticks = _ticks;
        _ticks = new long[ticks.Length];
        framePresented(target, time, ticks);
    }
}

internal enum ElementWork
{
    Measure,
    Arrange,
    OnRender,
}

/// <summary>What one element cost during a details recording. Times exclude its children.</summary>
internal sealed class ElementCost
{
    public long[] Ticks { get; } = new long[3];

    public int[] Counts { get; } = new int[3];

    public long TotalTicks => Ticks[0] + Ticks[1] + Ticks[2];
}

/// <summary>Adds up the per-element events of one UI thread.</summary>
internal sealed class ElementClock(Action<ElementWork, long, long, long, long> elementEnded)
{
    private readonly List<(ElementWork Work, long Element, long Start, long Inner)> _open = new();

    public void Begin(ElementWork work, long element, long time) => _open.Add((work, element, time, 0));

    public void End(ElementWork work, long element, long time)
    {
        var index = _open.FindLastIndex(open => open.Work == work && open.Element == element);
        if (index < 0)
            return;

        var (_, _, start, inner) = _open[index];
        _open.RemoveRange(index, _open.Count - index);
        if (index > 0)
            _open[index - 1] = _open[index - 1] with { Inner = _open[index - 1].Inner + time - start };
        elementEnded(work, element, start, time, time - start - inner);
    }
}
