namespace LeXtudio.DevFlow.Agent.Wpf.Rendering;

/// <summary>Names the one cause of slow frames, or the two largest when no single one explains them.</summary>
internal sealed record FrameVerdict(string Cause, string Text, int OverBudget, int Frames)
{
    private const double SingleCauseShare = 0.4;

    // Frames just above the budget would fit without anything they do. A short pause is then not what to look at.
    private const double SmallestPauseShare = 0.25;

    // A few refreshes are always lost to the system. Below this share nobody sees it.
    private const double LateShare = 0.02;

    private const string GarbageCollection = "garbageCollection";
    private const string GarbageHint = "Look at what the application allocates in every frame.";

    private static string Pauses(IEnumerable<RenderedFrame> frames) =>
        FormattableString.Invariant($"{RenderingRecorder.Milliseconds(frames.Sum(frame => frame.GcPauseTicks)):0.#} ms in all");

    /// <summary>Refreshes that got no frame while an animation wanted one.</summary>
    public int Missed { get; private init; }

    /// <summary>The part of <see cref="Missed"/> before frames whose work fitted into the budget: they were late, not slow.</summary>
    public int MissedWithinBudget { get; private init; }

    /// <summary>The words for each cause. Layout covers three stages, because the user fixes them in the same place.</summary>
    private static readonly (string Cause, string Words, string Hint, FrameStage[] Stages)[] Causes =
    [
        ("layout", "layout", "Record details to see which elements are measured and arranged most often.",
            [FrameStage.Layout, FrameStage.Measure, FrameStage.Arrange]),
        ("otherWork", "other work on the UI thread", "Look at the application's own event handlers, timers and dispatcher callbacks.",
            [FrameStage.OtherWork]),
        ("animation", "animation", "Look at how many animations run at the same time.", [FrameStage.Animation]),
        ("findChanges", "looking for changed visuals", "Look at the number of visuals in the window.", [FrameStage.FindChanges]),
        ("replay", "replaying changed visuals", "Look for visuals that change in every frame.", [FrameStage.Replay]),
        ("waitForSurface", "waiting for a free surface", "The GPU or the display is behind; without GPU time the recorder cannot tell which.",
            [FrameStage.WaitForSurface]),
        ("render", "rendering", "Look at draw calls, cache misses and texture uploads.", [FrameStage.Render]),
        ("present", "presenting", "The GPU or the display is behind; without GPU time the recorder cannot tell which.", [FrameStage.Present]),
    ];

    /// <param name="frames">The frames to judge.</param>
    /// <param name="budgetTicks">What a frame may take, or null for one refresh of the display that it was drawn for.</param>
    public static FrameVerdict Of(IReadOnlyList<RenderedFrame> frames, long? budgetTicks = null)
    {
        var slow = frames.Where(frame => frame.WorkTicks > (budgetTicks ?? frame.BudgetTicks)).ToList();
        var missed = frames.Sum(frame => frame.MissedRefreshes);
        var late = missed - slow.Sum(frame => frame.MissedRefreshes);
        return OfWork(frames, slow, missed, late, budgetTicks) with { Missed = missed, MissedWithinBudget = late };
    }

    private static FrameVerdict OfWork(IReadOnlyList<RenderedFrame> frames, List<RenderedFrame> slow, int missed, int late, long? budgetTicks)
    {
        if (late > missed - late && late >= LateShare * (frames.Count + missed))
        {
            // A pause that took at least half of the lost time explains the frame.
            var paused = frames.Except(slow).Where(frame => frame.MissedRefreshes > 0 && frame.GcPauseTicks * 2 >= frame.MissedRefreshes * frame.RefreshTicks).ToList();
            if (paused.Sum(frame => frame.MissedRefreshes) * 2 > late)
            {
                return new(GarbageCollection, $"Late because of garbage collection: its pauses explain {paused.Sum(frame => frame.MissedRefreshes)} of the {late} refreshes " +
                    $"that got no frame ({Pauses(paused)}). {GarbageHint}", slow.Count, frames.Count);
            }

            return new("late", $"Late, not slow: {late} of {frames.Count + missed} refreshes got no frame although the work would have fitted. " +
                "Garbage collection does not explain it. Look at the frame pacing and the load of the system.", slow.Count, frames.Count);
        }

        if (slow.Count == 0)
            return new("none", frames.Count == 0 ? "No frames were presented." : "Every frame was within the budget.", 0, frames.Count);

        var stopped = slow.Where(frame => frame.WorkTicks - frame.GcPauseTicks <= (budgetTicks ?? frame.BudgetTicks)).ToList();
        if (stopped.Count * 2 > slow.Count && stopped.Sum(frame => frame.GcPauseTicks) >= SmallestPauseShare * stopped.Sum(frame => frame.WorkTicks))
        {
            return new(GarbageCollection, $"Slow because of garbage collection: {stopped.Count} of {slow.Count} slow frames would have fitted without its pauses " +
                $"({Pauses(stopped)}). {GarbageHint}", slow.Count, frames.Count);
        }

        double total = slow.Sum(frame => frame.WorkTicks);
        var pause = slow.Sum(frame => frame.GcPauseTicks) / total;
        if (pause >= SingleCauseShare)
        {
            return new(GarbageCollection, $"Slow because of garbage collection ({pause:P0} of the time in slow frames, {Pauses(slow)}). {GarbageHint}",
                slow.Count, frames.Count);
        }

        var shares = Causes
            .Select(cause => (cause, share: slow.Sum(frame => cause.Stages.Sum(stage => frame.StageTicks[(int)stage])) / total))
            .OrderByDescending(item => item.share)
            .ToList();
        var (first, share) = shares[0];
        if (share >= SingleCauseShare)
            return new(first.Cause, $"Slow because of {first.Words} ({share:P0} of the time in slow frames). {first.Hint}", slow.Count, frames.Count);

        var (second, secondShare) = shares[1];
        return new("mixed", $"Slow for more than one reason: {first.Words} ({share:P0}) and {second.Words} ({secondShare:P0}).", slow.Count, frames.Count);
    }
}
