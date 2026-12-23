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
        => TakesText(target) && canDeliver(target) && TryTextInput(() => pointResolver(target), text, replace);

    /// <summary>
    /// Whether the target is an editor, going by the name of its class or a base class. Keys sent to anything else, a label
    /// for example, change nothing, while the caller's fallback can still set its text.
    /// </summary>
    internal static bool TakesText(object? target)
    {
        for (var type = target?.GetType(); type is not null; type = type.BaseType)
        {
            if (type.Name.EndsWith("TextBox", StringComparison.Ordinal)
                || type.Name is "TextBoxBase" or "TextBase" or "PasswordBox" or "RichEditBox" or "AutoSuggestBox")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Native input is only queued when an action returns. This passes the action's answer on once the application has
    /// handled the input (at most about a second later), so that a request that follows sees its effect.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="onUIThread">Runs a check on the thread that owns the window and returns its answer.</param>
    public static async Task<object?> WhenHandledAsync(Task<object?> action, Func<Func<bool>, Task<bool>> onUIThread)
    {
        var result = await action.ConfigureAwait(false);
        if (!OperatingSystem.IsWindows() || result is not ActionSimulationResult { SimulationMode: SimulationModes.Native })
            return result;

        // Twice in a row: the input reaches the window's queue a moment after it was sent.
        for (int attempt = 0, quiet = 0; attempt < 50 && quiet < 2; attempt++)
        {
            await Task.Delay(20).ConfigureAwait(false);
            try
            {
                quiet = await onUIThread(WindowsNativeInput.IsInputQueueEmpty).ConfigureAwait(false) ? quiet + 1 : 0;
            }
            catch (Exception)
            {
                break; // the input closed the window or ended the application
            }
        }

        return result;
    }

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
        => (normalizedKey is "enter" or "return" || TakesText(target))
            && canDeliver(target) && TryKeyInput(() => pointResolver(target), normalizedKey, insertText);

    public static bool TryKeyInput(Func<WindowsScreenPoint?> pointResolver, string normalizedKey, string? insertText)
    {
        if (normalizedKey is "enter" or "return")
            return TrySpecialKey(pointResolver, WindowsNativeInput.VirtualKeyReturn);

        if (normalizedKey is "backspace" or "delete")
            return TrySpecialKey(pointResolver, WindowsNativeInput.VirtualKeyBackspace);

        return !string.IsNullOrEmpty(insertText) && TryTextInput(pointResolver, insertText, replace: false);
    }
}
