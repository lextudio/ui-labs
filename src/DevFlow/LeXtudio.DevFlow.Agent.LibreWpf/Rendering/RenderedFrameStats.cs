using System.Diagnostics;
using Microsoft.Maui.DevFlow.Agent.Core.Profiling;

namespace LeXtudio.DevFlow.Agent.Wpf.Rendering;

/// <summary>
/// Gives DevFlow's profiler the frames that were really presented. Without it the profiler estimates about 60 frames per
/// second from its own timer, whatever the window does. WPF draws on demand, so an idle window presents 0.
/// </summary>
internal sealed class RenderedFrameStats(RenderingRecorder recorder) : INativeFrameStatsProvider
{
    // The limits that the profiler uses for its own estimate. On a display with a known rate, a frame janks when it takes
    // one and a half refreshes, which is about the same limit at 60 Hz.
    private const double JankMilliseconds = 24;
    private const double JankRefreshes = 1.5;
    private const double StallMilliseconds = 150;

    private long _lastSequence;
    private long _lastCollect;
    private bool _started;

    public bool IsSupported => RenderingRecorder.IsSupported;

    public bool ProvidesExactFrameTimings => true;

    public string Source => "openavalon.presented";

    public void Start()
    {
        if (_started)
            return;

        _started = true;
        recorder.Hold();
        _lastSequence = recorder.ReadFrames(null, 1).Frames.LastOrDefault()?.Sequence ?? 0;
        _lastCollect = Stopwatch.GetTimestamp();
    }

    public void Stop()
    {
        if (!_started)
            return;

        _started = false;
        recorder.Release();
    }

    public bool TryCollect(out NativeFrameStatsSnapshot snapshot)
    {
        snapshot = new NativeFrameStatsSnapshot { TsUtc = DateTime.UtcNow, Source = Source };
        if (!_started)
            return false;

        var frames = recorder.ReadFrames(_lastSequence, RenderingRecorder.FrameCapacity).Frames;
        var now = Stopwatch.GetTimestamp();
        var seconds = Math.Max(0.001, (now - _lastCollect) / (double)Stopwatch.Frequency);
        _lastCollect = now;
        snapshot.Fps = Math.Round(PresentedPerSecond(frames, seconds), 1);
        if (frames.Count == 0)
            return true;

        _lastSequence = frames[^1].Sequence;
        var work = frames.Select(frame => RenderingRecorder.Milliseconds(frame.WorkTicks)).Order().ToList();
        snapshot.FrameTimeMsP50 = work[work.Count / 2];
        snapshot.FrameTimeMsP95 = work[(int)((work.Count - 1) * 0.95)];
        snapshot.WorstFrameTimeMs = work[^1];
        snapshot.JankFrameCount = frames.Count(frame => RenderingRecorder.Milliseconds(frame.WorkTicks) >=
            (frame.RefreshTicks > 0 ? RenderingRecorder.Milliseconds(frame.RefreshTicks) * JankRefreshes : JankMilliseconds));
        snapshot.UiThreadStallCount = work.Count(milliseconds => milliseconds >= StallMilliseconds);
        return true;
    }

    /// <summary>The rate of the window that drew most. Two windows at 60 are not 120 frames per second.</summary>
    public static double PresentedPerSecond(IEnumerable<RenderedFrame> frames, double seconds) =>
        frames.GroupBy(frame => frame.Target).Select(target => target.Count()).DefaultIfEmpty().Max() / seconds;

    public void Dispose() => Stop();
}
