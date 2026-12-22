using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;

namespace LeXtudio.DevFlow.Agent.Wpf.Rendering;

/// <summary>One finished stage or element pass, kept for the trace file.</summary>
internal readonly record struct TraceInterval(byte Kind, bool IsElement, int Thread, long Element, long Start, long End);

/// <summary>
/// Reads WPF's and the renderer's trace events in process and joins them into frames. The events are process-wide, so there
/// is one recorder. It is off until somebody reads, and turns itself off when nobody has read for a while.
/// </summary>
internal sealed class RenderingRecorder : IDisposable
{
    internal const string WpfSource = "OpenAvalon-WPF";
    internal const string CompositionSource = "OpenAvalon-WPF-Composition";

    // MIL_PRESENTATION_NOPRESENT: the scene had not changed.
    private const long NotPresented = 1;

    // General, Perf, Animation, Layout, Graphics and Dispatcher of WPF's own ETW manifest.
    private const EventKeywords WpfKeywords = (EventKeywords)0x3183;
    private const EventKeywords CompositionKeywords = (EventKeywords)0x1002;

    internal const int FrameCapacity = 600;
    private const int StageCapacity = 16 * 1024;
    private const int ElementCapacity = 200_000;
    private const int LayoutStartCapacity = 10_000;
    internal static readonly long DefaultBudgetTicks = Stopwatch.Frequency / 60;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    public static RenderingRecorder Shared { get; } = new();

    [ThreadStatic] private static ThreadState? t_state;

    private readonly object _gate = new();
    private readonly RenderedFrame?[] _frames = new RenderedFrame?[FrameCapacity];
    private readonly TraceInterval[] _stages = new TraceInterval[StageCapacity];
    private readonly List<ThreadState> _threads = new();
    private readonly Dictionary<long, (long Time, long GcPause)> _lastPresents = new();
    private readonly Dictionary<(LayoutOrigin Origin, long Element), int> _layoutStarts = new();
    private readonly Func<TimeSpan> _gcPause;
    private readonly Dictionary<long, ElementCost> _costs = new();
    private readonly Dictionary<long, string> _typeNames = new();
    private readonly List<TraceInterval> _elements = new();
    private readonly Listener _listener;
    private readonly Timer _timer;
    private long _lastSequence;
    private long _stageCount;
    private long _lastRead;
    private long _startedAt;
    private long _detailsStartedAt;
    private long _detailsEndsAt;
    private long _detailsTicks;
    private int _holds;
    private int _generation;
    private bool _live;
    private volatile bool _details;

    /// <param name="gcPause">The time that garbage collection has stopped all threads so far.</param>
    internal RenderingRecorder(Func<TimeSpan>? gcPause = null)
    {
        _gcPause = gcPause ?? GC.GetTotalPauseDuration;
        _listener = new Listener(this);
        _timer = new Timer(_ => StopWhatNobodyNeeds());
    }

    /// <summary>False for an OpenAvalon version that does not publish its frames.</summary>
    /// <remarks>The renderer creates its source with the first frame, so the type is asked for as well.</remarks>
    public static bool IsSupported =>
        HasSource(CompositionSource)
        || Type.GetType("System.Windows.Media.ProGPU.WpfCompositionEventSource, OpenAvalon.Wpf", throwOnError: false) != null;

    /// <summary>False when WPF's own events are missing, so that layout, animation and other work are unknown rather than zero.</summary>
    public static bool HasWpfEvents => HasSource(WpfSource);

    /// <summary>
    /// False when the native MIL draws, as on Windows by default. It runs on a thread of its own and traces to ETW only, so a
    /// frame then has the work of the UI thread, and the time to render and present it is unknown rather than zero.
    /// </summary>
    /// <remarks>The managed renderer creates its source with the first frame. Off Windows there is no other renderer.</remarks>
    public static bool HasRendererStages => !OperatingSystem.IsWindows() || HasSource(CompositionSource);

    public bool IsRecordingDetails => _details;

    public bool IsLive { get { lock (_gate) return _live; } }

    private static bool HasSource(string name) => EventSource.GetSources().Any(source => source.Name == name);

    /// <summary>Notes that somebody is reading, and starts recording if it was off.</summary>
    public void Touch()
    {
        lock (_gate)
        {
            _lastRead = Stopwatch.GetTimestamp();
            StartLive();
        }
    }

    /// <summary>Keeps recording without reads until <see cref="Release"/>.</summary>
    public void Hold()
    {
        lock (_gate)
        {
            _holds++;
            StartLive();
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            _holds = Math.Max(0, _holds - 1);
            _lastRead = Stopwatch.GetTimestamp();
        }
    }

    public void StartDetails(TimeSpan duration)
    {
        lock (_gate)
        {
            _lastRead = Stopwatch.GetTimestamp();
            StartLive();
            _costs.Clear();
            _typeNames.Clear();
            _elements.Clear();
            _layoutStarts.Clear();
            _generation++; // Drops elements that were open in an earlier recording.
            _detailsStartedAt = Stopwatch.GetTimestamp();
            _detailsEndsAt = _detailsStartedAt + (long)(duration.TotalSeconds * Stopwatch.Frequency);
            _detailsTicks = 0;
            _details = true;
            _listener.Enable(EventLevel.Verbose);
            _timer.Change(duration, TimeSpan.FromSeconds(2));
        }
    }

    public void StopDetails()
    {
        lock (_gate)
        {
            if (!_details)
                return;

            _details = false;
            _detailsTicks = Stopwatch.GetTimestamp() - _detailsStartedAt;

            // An EventSource only raises its level while it stays enabled, so lowering it needs a restart. End events written
            // in between are lost, so every thread starts over.
            _listener.Disable();
            _generation++;
            _listener.Enable(EventLevel.Informational);
        }
    }

    /// <summary>
    /// Frames after a sequence number, oldest first, or the newest ones for a null <paramref name="after"/>. The last one
    /// returned is where the next read continues, so a limit never skips a frame.
    /// </summary>
    public (List<RenderedFrame> Frames, long Missed) ReadFrames(long? after, int limit)
    {
        Touch();
        lock (_gate)
        {
            var oldest = Math.Max(1, _lastSequence - FrameCapacity + 1);
            // A number from an earlier run of the application is higher than any here: start again.
            var from = after is { } value && value <= _lastSequence ? value + 1 : after is null ? _lastSequence - limit + 1 : 1;
            var first = Math.Max(oldest, from);
            var frames = new List<RenderedFrame>();
            for (var sequence = first; sequence <= _lastSequence && frames.Count < limit; sequence++)
                frames.Add(_frames[sequence % FrameCapacity]!);
            return (frames, after is null ? 0 : first - from);
        }
    }

    /// <summary>The frames presented in the last <paramref name="window"/>, and how long the recorder has really watched.</summary>
    public (List<RenderedFrame> Frames, double Seconds) ReadRecent(TimeSpan window)
    {
        Touch();
        var now = Stopwatch.GetTimestamp();
        lock (_gate)
        {
            var from = Math.Max(_startedAt, now - (long)(window.TotalSeconds * Stopwatch.Frequency));
            return (_frames.OfType<RenderedFrame>().Where(frame => frame.PresentedAt > from).OrderBy(frame => frame.Sequence).ToList(),
                (now - from) / (double)Stopwatch.Frequency);
        }
    }

    /// <summary>The longest work now running on a UI thread, or null when all of them are idle.</summary>
    public (FrameStage Stage, double Milliseconds)? ReadBusy()
    {
        lock (_gate)
        {
            var busy = _threads
                .Select(thread => (thread.Frame.BusyStage, Since: thread.Frame.BusySince))
                .Where(item => item.Since != 0)
                .OrderBy(item => item.Since)
                .FirstOrDefault();
            return busy.Since == 0 ? null : (busy.BusyStage, Milliseconds(Stopwatch.GetTimestamp() - busy.Since));
        }
    }

    public (Dictionary<long, ElementCost> Costs, Dictionary<long, string> TypeNames, double Seconds) ReadDetails()
    {
        lock (_gate)
        {
            var ticks = _details ? Stopwatch.GetTimestamp() - _detailsStartedAt : _detailsTicks;
            // The costs keep changing while the recording runs.
            var costs = _costs.ToDictionary(pair => pair.Key, pair =>
            {
                var copy = new ElementCost();
                pair.Value.Ticks.CopyTo(copy.Ticks, 0);
                pair.Value.Counts.CopyTo(copy.Counts, 0);
                return copy;
            });
            return (costs, new(_typeNames), ticks / (double)Stopwatch.Frequency);
        }
    }

    /// <summary>What started the layouts of the last details recording, the most frequent first.</summary>
    public List<(LayoutOrigin Origin, long Element, int Count)> ReadLayoutStarts()
    {
        lock (_gate)
            return _layoutStarts.OrderByDescending(pair => pair.Value).Select(pair => (pair.Key.Origin, pair.Key.Element, pair.Value)).ToList();
    }

    public (List<TraceInterval> Intervals, Dictionary<long, string> TypeNames) ReadTrace()
    {
        lock (_gate)
        {
            var intervals = new List<TraceInterval>();
            for (var index = Math.Max(0, _stageCount - StageCapacity); index < _stageCount; index++)
                intervals.Add(_stages[index % StageCapacity]);
            intervals.AddRange(_elements);
            return (intervals, new(_typeNames));
        }
    }

    public static double Milliseconds(long ticks) => ticks * 1000d / Stopwatch.Frequency;

    public void Dispose()
    {
        _timer.Dispose();
        _listener.Dispose();
    }

    private void StartLive()
    {
        if (_live)
            return;

        _live = true;
        _generation++;
        _threads.Clear();
        _lastPresents.Clear();
        _startedAt = Stopwatch.GetTimestamp();
        // Enabling takes EventSource's own lock inside this one. No event handler here runs under that lock.
        _listener.Enable(EventLevel.Informational);
        _timer.Change(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    private void StopWhatNobodyNeeds()
    {
        if (_details && Stopwatch.GetTimestamp() >= Volatile.Read(ref _detailsEndsAt))
            StopDetails();

        lock (_gate)
        {
            if (!_live || _details || _holds > 0 || Stopwatch.GetElapsedTime(_lastRead) < ReadTimeout)
                return;

            _live = false;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _listener.Disable();
        }
    }

    private ThreadState CurrentThread()
    {
        var state = t_state;
        if (state is not null && state.Owner == this && state.Generation == Volatile.Read(ref _generation))
            return state;

        lock (_gate)
        {
            state = new ThreadState(this, _generation);
            _threads.RemoveAll(thread => thread.ThreadId == state.ThreadId);
            _threads.Add(state);
        }

        return t_state = state;
    }

    /// <summary>One event of either source. Called on the thread that wrote it.</summary>
    internal void Record(int id, long target, string? arguments, long time)
    {
        switch (id)
        {
            case 6001: CurrentThread().Frame.Begin(FrameStage.Animation, time); break;
            case 6002: CurrentThread().Frame.End(FrameStage.Animation, time); break;
            case 7001: CurrentThread().Frame.Begin(FrameStage.Layout, time); break;
            case 7002 or 7015: CurrentThread().Frame.End(FrameStage.Layout, time); break;
            case 7005: CurrentThread().Frame.Begin(FrameStage.Measure, time); break;
            case 7006 or 7007: CurrentThread().Frame.End(FrameStage.Measure, time); break;
            case 7010: CurrentThread().Frame.Begin(FrameStage.Arrange, time); break;
            case 7011 or 7012: CurrentThread().Frame.End(FrameStage.Arrange, time); break;
            case 12001: CurrentThread().Frame.Begin(FrameStage.OtherWork, time); break;
            case 12002: CurrentThread().Frame.End(FrameStage.OtherWork, time); break;
            case 11027: CurrentThread().Frame.Begin(FrameStage.Replay, time); break;
            case 11028: CurrentThread().Frame.End(FrameStage.Replay, time); break;
            case 11030: CurrentThread().Frame.Begin(FrameStage.FindChanges, time); break;
            case 11031: CurrentThread().Frame.End(FrameStage.FindChanges, time); break;
            case 11032: CurrentThread().Frame.Begin(FrameStage.Render, time); break;
            case 11033: CurrentThread().Frame.End(FrameStage.Render, time); break;
            case 11034: CurrentThread().Frame.Begin(FrameStage.Present, time); break;
            case 11035: CurrentThread().Frame.End(FrameStage.Present, time, target); break;
            // The native MIL has no events of its own here. WPF's Precompute and Compile are what the managed renderer calls
            // FindChanges and Replay; then WPF commits the frame to MIL's thread, which answers when it has presented it.
            case 11055: CurrentThread().Frame.Begin(FrameStage.FindChanges, time); break;
            case 11056: CurrentThread().Frame.End(FrameStage.FindChanges, time); break;
            case 11057: CurrentThread().Frame.Begin(FrameStage.Replay, time); break;
            case 11058: CurrentThread().Frame.End(FrameStage.Replay, time); break;
            case 11060: CurrentThread().Frame.Commit(time); break;
            case 11061 when ReadSecondNumber(arguments) is { } result:
                // One answer is for all windows of the UI thread. A negative number cannot be taken for a window.
                CurrentThread().Frame.Answer(result != NotPresented, time, -CurrentThread().ThreadId);
                break;
            case 11062 when ReadNumber(arguments) is { } delay: CurrentThread().Refresh.Schedule(delay); break;
            case 20002: CurrentThread().Refresh.Skip(target, time); break;
            // Another session, such as dotnet-trace, can raise the level while no details are wanted.
            case 11 or 7008 or 7009 or 7013 or 7014 or 7023 or 11063 or 11064 when _details:
                RecordElement(id, arguments, time);
                break;
        }
    }

    /// <summary>The refresh that the window's last frame is for. It follows that frame's present, on the same thread.</summary>
    internal void RecordRefresh(long target, long display, long period, long refresh, long time)
    {
        var (missed, shares) = CurrentThread().Refresh.Present(target, display, period, refresh, time);
        lock (_gate)
        {
            for (var sequence = _lastSequence; sequence > 0 && sequence > _lastSequence - FrameCapacity; sequence--)
            {
                ref var frame = ref _frames[sequence % FrameCapacity];
                if (frame!.Target != target)
                    continue;

                frame = frame with { RefreshTicks = period, MissedRefreshes = missed, SharesRefresh = shares };
                break;
            }
        }
    }

    private void RecordElement(int id, string? arguments, long time)
    {
        if (ReadElement(arguments) is not { } element)
            return;

        switch (id)
        {
            case 11:
                var names = arguments!.Split('"', 3);
                if (names.Length > 1)
                {
                    lock (_gate)
                        _typeNames[element] = names[1];
                }
                break;
            case 7008: CurrentThread().Element.Begin(ElementWork.Measure, element, time); break;
            case 7009: CurrentThread().Element.End(ElementWork.Measure, element, time); break;
            case 7013: CurrentThread().Element.Begin(ElementWork.Arrange, element, time); break;
            case 7014: CurrentThread().Element.End(ElementWork.Arrange, element, time); break;
            case 7023:
                if (LayoutOrigin.Current() is { } origin)
                    AddLayoutStart(origin, element);
                break;
            case 11063: CurrentThread().Element.Begin(ElementWork.OnRender, element, time); break;
            case 11064: CurrentThread().Element.End(ElementWork.OnRender, element, time); break;
        }
    }

    /// <summary>The only number of a JSON array such as <c>[8.33]</c>.</summary>
    internal static double? ReadNumber(string? arguments) =>
        arguments is ['[', .., ']'] && double.TryParse(arguments.AsSpan(1, arguments.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    /// <summary>The first number of a JSON array such as <c>[42,100,26.5]</c>.</summary>
    internal static long? ReadElement(string? arguments)
    {
        if (arguments is not ['[', ..])
            return null;

        var end = arguments.AsSpan(1).IndexOfAny(',', ']');
        return end > 0 && long.TryParse(arguments.AsSpan(1, end), NumberStyles.None, CultureInfo.InvariantCulture, out var element)
            ? element
            : null;
    }

    /// <summary>The second and last number of a JSON array such as <c>[123456,3]</c>.</summary>
    internal static long? ReadSecondNumber(string? arguments)
    {
        if (arguments is not ['[', .., ']'])
            return null;

        var numbers = arguments.AsSpan(1, arguments.Length - 2);
        var comma = numbers.IndexOf(',');
        return comma > 0 && long.TryParse(numbers[(comma + 1)..], NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    internal void AddLayoutStart(LayoutOrigin origin, long element)
    {
        lock (_gate)
        {
            if (_layoutStarts.TryGetValue((origin, element), out var count) || _layoutStarts.Count < LayoutStartCapacity)
                _layoutStarts[(origin, element)] = count + 1;
        }
    }

    private void AddFrame(long target, long time, long[] ticks)
    {
        var gcPause = (long)(_gcPause().TotalSeconds * Stopwatch.Frequency);
        lock (_gate)
        {
            _lastSequence++;
            _frames[_lastSequence % FrameCapacity] = new RenderedFrame(_lastSequence, target, time, ticks)
            {
                IntervalTicks = _lastPresents.TryGetValue(target, out var previous) ? time - previous.Time : 0,
                GcPauseTicks = previous.Time == 0 ? 0 : gcPause - previous.GcPause,
            };
            _lastPresents[target] = (time, gcPause);
        }
    }

    private void AddStage(int thread, FrameStage stage, long start, long end)
    {
        lock (_gate)
            _stages[_stageCount++ % StageCapacity] = new TraceInterval((byte)stage, false, thread, 0, start, end);
    }

    private void AddElement(int thread, ElementWork work, long element, long start, long end, long self)
    {
        lock (_gate)
        {
            if (!_costs.TryGetValue(element, out var cost))
                _costs.Add(element, cost = new ElementCost());
            cost.Ticks[(int)work] += self;
            cost.Counts[(int)work]++;
            if (_elements.Count < ElementCapacity)
                _elements.Add(new TraceInterval((byte)work, true, thread, element, start, end));
        }
    }

    private sealed class ThreadState
    {
        public ThreadState(RenderingRecorder owner, int generation)
        {
            Owner = owner;
            Generation = generation;
            ThreadId = Environment.CurrentManagedThreadId;
            Frame = new FrameClock(DefaultBudgetTicks, owner.AddFrame, (stage, start, end) => owner.AddStage(ThreadId, stage, start, end));
            Element = new ElementClock((work, element, start, end, self) => owner.AddElement(ThreadId, work, element, start, end, self));
        }

        public RenderingRecorder Owner { get; }
        public int Generation { get; }
        public int ThreadId { get; }
        public FrameClock Frame { get; }
        public RefreshClock Refresh { get; } = new();
        public ElementClock Element { get; }
    }

    private sealed class Listener(RenderingRecorder recorder) : EventListener
    {
        // No lock of its own: EventSource calls OnEventSourceCreated under its lock, and Enable needs that lock too.
        // A source created while Enable runs is found by at least one of them. -1 is off.
        private volatile int _level = -1;

        // The managed renderer presents its frames itself. WPF still commits to a MIL that draws nothing, and those events
        // would cut the managed frames in two.
        private volatile bool _managedRenderer;

        public void Enable(EventLevel level)
        {
            _level = (int)level;
            foreach (var source in EventSource.GetSources())
                EnableSource(source);
        }

        public void Disable()
        {
            _level = -1;
            foreach (var source in EventSource.GetSources())
            {
                if (source.Name is WpfSource or CompositionSource)
                    DisableEvents(source);
            }
        }

        protected override void OnEventSourceCreated(EventSource source) => EnableSource(source);

        private void EnableSource(EventSource source)
        {
            if (source.Name == CompositionSource)
                _managedRenderer = true;

            var level = _level;
            if (level < 0)
                return;

            if (source.Name == WpfSource)
                EnableEvents(source, (EventLevel)level, WpfKeywords);
            else if (source.Name == CompositionSource)
                EnableEvents(source, EventLevel.Informational, CompositionKeywords);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            // Another listener can have enabled the source, and EventSource.Write then calls every listener.
            if (_level < 0)
                return;

            var time = Stopwatch.GetTimestamp();
            if (e.EventSource.Name == WpfSource)
            {
                if (e.Payload is [int id, string arguments, ..] && !(_managedRenderer && id is 11060 or 11061))
                    recorder.Record(id, 0, arguments, time);
            }
            else if (e.EventSource.Name == CompositionSource && e.EventId == 20001)
            {
                if (e.Payload is [long window, long display, long period, long refresh, ..])
                    recorder.RecordRefresh(window, display, period, refresh, time);
            }
            else if (e.EventSource.Name == CompositionSource && e.Payload is [long target, ..])
            {
                recorder.Record(e.EventId, target, null, time);
            }
        }
    }
}
