namespace LeXtudio.DevFlow.Agent.Core;

public static class WindowsNativeActions
{
    /// <summary>
    /// Attempts a native tap, optionally gated on the target being able to receive the click.
    /// </summary>
    /// <remarks>
    /// <paramref name="canDeliver"/> exists because sending the click is not the same as the click landing.
    /// On a headless Windows runner the input APIs succeed while nothing receives them, so an unguarded
    /// native tap reports success and the caller's semantic fallback never runs. Gating on the target window
    /// being foreground keeps native input on a real desktop and lets the fallback take over when it cannot work.
    /// </remarks>
    public static bool TryTap<TTarget>(
        TTarget target,
        Func<TTarget, WindowsScreenPoint?> pointResolver,
        Func<TTarget, bool>? canDeliver = null)
    {
        if (canDeliver is not null && !canDeliver(target))
        {
            return false;
        }

        return TryTap(() => pointResolver(target));
    }

    public static bool TryTap(Func<WindowsScreenPoint?> pointResolver)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var point = pointResolver();
        return point is WindowsScreenPoint screenPoint
            && WindowsNativeInput.TrySendClick(screenPoint.X, screenPoint.Y);
    }

    public static bool TryRightTap<TTarget>(TTarget target, Func<TTarget, WindowsScreenPoint?> pointResolver)
        => TryRightTap(() => pointResolver(target));

    public static bool TryRightTap(Func<WindowsScreenPoint?> pointResolver)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        var point = pointResolver();
        return point is WindowsScreenPoint screenPoint
            && WindowsNativeInput.TrySendRightClick(screenPoint.X, screenPoint.Y);
    }

    /// <summary>
    /// Clicks the target and types into it. The keys go to whichever window is in front, so <paramref name="canDeliver"/>
    /// has to say whether that is the target's; see <see cref="TryTap{TTarget}"/>.
    /// </summary>
    public static bool TryTextInput<TTarget>(TTarget target, Func<TTarget, WindowsScreenPoint?> pointResolver, string text, bool replace,
        Func<TTarget, bool> canDeliver)
        => canDeliver(target) && TryTextInput(() => pointResolver(target), text, replace);

    public static bool TryTextInput(Func<WindowsScreenPoint?> pointResolver, string text, bool replace)
    {
        if (!TryTap(pointResolver))
            return false;

        if (replace && !WindowsNativeInput.TrySendChord(WindowsNativeInput.VirtualKeyControl, WindowsNativeInput.VirtualKeyA))
            return false;

        if (replace && !WindowsNativeInput.TrySendVirtualKey(WindowsNativeInput.VirtualKeyBackspace))
            return false;

        return string.IsNullOrEmpty(text) || WindowsNativeInput.TrySendUnicodeText(text);
    }

    public static bool TrySpecialKey<TTarget>(TTarget target, Func<TTarget, WindowsScreenPoint?> pointResolver, ushort virtualKey)
        => TrySpecialKey(() => pointResolver(target), virtualKey);

    public static bool TrySpecialKey(Func<WindowsScreenPoint?> pointResolver, ushort virtualKey)
    {
        if (!TryTap(pointResolver))
            return false;

        return WindowsNativeInput.TrySendVirtualKey(virtualKey);
    }

    /// <summary>Clicks the target and presses a key; <paramref name="canDeliver"/> as for typing text.</summary>
    public static bool TryKeyInput<TTarget>(TTarget target, Func<TTarget, WindowsScreenPoint?> pointResolver, string normalizedKey, string? insertText,
        Func<TTarget, bool> canDeliver)
        => canDeliver(target) && TryKeyInput(() => pointResolver(target), normalizedKey, insertText);

    public static bool TryKeyInput(Func<WindowsScreenPoint?> pointResolver, string normalizedKey, string? insertText)
    {
        if (normalizedKey is "enter" or "return")
            return TrySpecialKey(pointResolver, WindowsNativeInput.VirtualKeyReturn);

        if (normalizedKey is "backspace" or "delete")
            return TrySpecialKey(pointResolver, WindowsNativeInput.VirtualKeyBackspace);

        return !string.IsNullOrEmpty(insertText) && TryTextInput(pointResolver, insertText, replace: false);
    }
}
