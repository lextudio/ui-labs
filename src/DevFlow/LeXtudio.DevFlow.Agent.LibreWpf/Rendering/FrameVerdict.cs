namespace LeXtudio.DevFlow.Agent.Wpf.Rendering;

/// <summary>Names the one cause of slow frames, or the two largest when no single one explains them.</summary>
internal sealed record FrameVerdict(string Cause, string Text, int OverBudget, int Frames)
{
    private const double SingleCauseShare = 0.4;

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

    public static FrameVerdict Of(IReadOnlyList<RenderedFrame> frames, long budgetTicks)
    {
        var slow = frames.Where(frame => frame.WorkTicks > budgetTicks).ToList();
        if (slow.Count == 0)
            return new("none", frames.Count == 0 ? "No frames were presented." : "Every frame was within the budget.", 0, frames.Count);

        double total = slow.Sum(frame => frame.WorkTicks);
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
