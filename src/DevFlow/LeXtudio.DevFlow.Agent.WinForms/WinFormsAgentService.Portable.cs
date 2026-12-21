#if LIBREWINFORMS
using System.Drawing;
using System.Windows.Forms;
using LeXtudio.DevFlow.Agent.Core;
using LibreWinForms.Platform;

namespace LeXtudio.DevFlow.Agent.WinForms;

/// <summary>
/// Pointer and keyboard input for OpenAvalon's Windows Forms, delivered through
/// <see cref="LibreControlHosting.DispatchInput"/>: the entry point a real window uses, so hit testing, capture,
/// focus and the order of the events are those of real input. It works on Windows, macOS and Linux alike, and also
/// while the session is locked or another application is in front, because the operating system takes no part in it.
/// </summary>
public sealed partial class WinFormsAgentService
{
    private const string PortableMode = "portable-winforms";

    /// <summary>
    /// How long a request waits for its input to be handled. A click that opens a modal dialog returns only when
    /// the dialog closes, so the response says that the handler is still running instead of blocking the caller
    /// that has to close it.
    /// </summary>
    private static readonly TimeSpan HandlerTimeout = TimeSpan.FromSeconds(3);

    // All of this state belongs to the UI thread.
    private readonly List<(Control Root, LibrePointerButton Button)> _pressed = [];
    private LibreInputModifiers _heldModifiers;

    /// <summary>A place to send input to: a top-level control and a point in its client coordinates.</summary>
    private sealed record PointerTarget(Control Root, Point Client)
    {
        public Point Screen => Root.PointToScreen(Client);
    }

    protected override Task<object?> TryClickResponseAsync(ClickRequest request)
        => PointerAsync(request, press: true, release: true);

    protected override Task<object?> TryPressResponseAsync(ClickRequest request)
        => PointerAsync(request, press: true, release: false);

    protected override Task<object?> TryReleaseResponseAsync(ClickRequest request)
        => PointerAsync(request, press: false, release: true);

    protected override Task<object?> TryDragMoveResponseAsync(ClickRequest request)
        => PointerAsync(request, press: false, release: false);

    private Task<object?> PointerAsync(ClickRequest request, bool press, bool release)
    {
        if (!TryParseButton(request.Button, out var button))
            return Failure($"unknown button '{request.Button}'; use left, right or middle");

        return RunInputAsync(() =>
        {
            PointerTarget target;
            if (press)
            {
                target = ResolvePoint(request.X!.Value, request.Y!.Value, request.Global);
            }
            else
            {
                var held = FindHeld(string.IsNullOrWhiteSpace(request.Button) ? null : button);
                button = held.Button;
                target = new PointerTarget(held.Root, ToClient(held.Root, request.X!.Value, request.Y!.Value, request.Global));
            }

            SendPointer(target, LibreInputEventKind.PointerMove, press ? LibrePointerButton.None : button);
            if (press)
            {
                for (var click = Math.Max(1, request.ClickCount); click > 0; click--)
                {
                    Press(target, button);
                    if (release)
                        Release(target, button);
                }
            }
            else if (release)
            {
                Release(target, button);
            }

            return PointerResult(target, button);
        });
    }

    protected override Task<object?> TryMoveResponseAsync(MoveRequest request) => RunInputAsync(() =>
    {
        var target = string.IsNullOrWhiteSpace(request.ElementId)
            ? ResolvePoint(request.X!.Value, request.Y!.Value, request.Global)
            : ResolveElement(request.ElementId);
        SendPointer(target, LibreInputEventKind.PointerMove);
        return PointerResult(target, LibrePointerButton.None);
    });

    protected override Task<object?> TryRightTapResponseAsync(string elementId) => RunInputAsync(() =>
    {
        var target = ResolveElement(elementId);
        SendPointer(target, LibreInputEventKind.PointerMove);
        Press(target, LibrePointerButton.Secondary);
        Release(target, LibrePointerButton.Secondary);
        return PointerResult(target, LibrePointerButton.Secondary);
    });

    protected override Task<object?> TryDragResponseAsync(DragRequest request) => RunInputAsync(() =>
    {
        var start = !string.IsNullOrWhiteSpace(request.FromId)
            ? ResolveElement(request.FromId)
            : request is { FromX: { } fromX, FromY: { } fromY }
                ? ResolvePoint(fromX, fromY, request.Global)
                : throw new InputException("fromId, or fromX and fromY, is required");

        // The press captures the pointer, so the end point is measured in the window the drag starts in, even when
        // it lies outside of it.
        Point to;
        if (!string.IsNullOrWhiteSpace(request.ToId))
            to = start.Root.PointToClient(ResolveElement(request.ToId).Screen);
        else if (request is { ToX: { } toX, ToY: { } toY })
            to = ToClient(start.Root, toX, toY, request.Global);
        else if (request.Dx.HasValue || request.Dy.HasValue)
            to = new Point(start.Client.X + Round(request.Dx ?? 0), start.Client.Y + Round(request.Dy ?? 0));
        else
            throw new InputException("toId, toX and toY, or dx/dy, is required");

        var steps = Math.Clamp(request.Steps ?? 24, 1, 1000);
        SendPointer(start, LibreInputEventKind.PointerMove);
        Press(start, LibrePointerButton.Primary);
        for (var step = 1; step <= steps; step++)
        {
            var point = new Point(
                start.Client.X + ((to.X - start.Client.X) * step / steps),
                start.Client.Y + ((to.Y - start.Client.Y) * step / steps));
            SendPointer(start with { Client = point }, LibreInputEventKind.PointerMove, LibrePointerButton.Primary);
        }

        Release(start with { Client = to }, LibrePointerButton.Primary);
        return new
        {
            ok = true,
            success = true,
            mode = PortableMode,
            from = new { x = start.Screen.X, y = start.Screen.Y },
            to = new { x = start.Root.PointToScreen(to).X, y = start.Root.PointToScreen(to).Y },
            steps
        };
    });

    /// <summary>
    /// Clicks an element with the pointer. A control that the pointer cannot reach, because it is covered or scrolled
    /// out of sight, is activated through its own API instead; the response's mode says which of the two happened.
    /// </summary>
    protected override Task<object?> TryTapResponseAsync(string elementId) => RunInputAsync(() =>
    {
        if (_walker.ResolveControlById(elementId) is not { } control)
        {
            // An item inside a control (a list view item, a menu item) has no such API.
            Tap(ResolveElement(elementId));
            return CreateSuccessResult(PortableMode, elementId);
        }

        if (!control.Enabled)
            throw new InputException($"element '{elementId}' is disabled");
        ThrowIfBlocked(control.TopLevelControl ?? control);
        if (TryResolveElement(elementId, out _) is not { } target || !IsReached(control, DeepestChildAt(target.Root, target.Client)))
            return TapControl(control, elementId);

        Tap(target);
        return CreateSuccessResult(PortableMode, elementId);
    });

    // The parts of a spin box belong to it. Other containers show their children as elements of their own, and tapping
    // the container must not press the child that happens to be in its middle.
    private static bool IsReached(Control control, Control hit)
        => ReferenceEquals(control, hit) || (control is UpDownBase && control.Contains(hit));

    private void Tap(PointerTarget target)
    {
        SendPointer(target, LibreInputEventKind.PointerMove);
        Press(target, LibrePointerButton.Primary);
        Release(target, LibrePointerButton.Primary);
    }

    /// <summary>Turns the wheel over an element. Positive deltas scroll down, as in the other agents.</summary>
    protected override Task<object?> TryScrollResponseAsync(string elementId, double deltaX, double deltaY)
        => RunInputAsync(() =>
        {
            if (_walker.ResolveControlById(elementId) is ScrollableControl { AutoScroll: true } panel)
            {
                ScrollBy(panel, deltaX, deltaY);
                return CreateSuccessResult(SimulationModes.Semantic, elementId, deltaX: deltaX, deltaY: deltaY);
            }

            if (deltaY == 0)
                throw new InputException("this element scrolls with the wheel, which only turns vertically: deltaY is required");

            var target = ResolveElement(elementId);
            SendPointer(target, LibreInputEventKind.PointerMove);
            Send(target.Root, new LibreInputEvent(
                LibreInputEventKind.PointerWheel, Environment.TickCount64, _heldModifiers, LibreKey.Unknown, null,
                new LibrePoint(target.Client.X, target.Client.Y), new LibrePoint(0, -Round(deltaY)), LibrePointerButton.None));
            return CreateSuccessResult(PortableMode, elementId, deltaX: deltaX, deltaY: deltaY);
        });

    /// <summary>
    /// Types into an element, or into whatever has the focus when no element is named. <paramref name="key"/> is a
    /// key with optional modifiers ("Enter", "ctrl+a", "shift+Down"); <paramref name="text"/> is typed character by
    /// character.
    /// </summary>
    protected override Task<object?> TryKeyAsync(string? elementId, string? key, string? text) => RunInputAsync(() =>
    {
        var root = FocusForKeys(elementId);
        if (!string.IsNullOrEmpty(key) && TryParseKey(key, out var parsed, out var modifiers))
        {
            // A key held with /actions/keydown counts like one named in the request.
            var typed = CharacterOf(key, _heldModifiers | modifiers);
            SendKey(root, LibreInputEventKind.KeyDown, parsed, modifiers);
            if (typed is not null)
                SendText(root, typed);
            SendKey(root, LibreInputEventKind.KeyUp, parsed, modifiers);
        }
        else if (!string.IsNullOrEmpty(key) && string.IsNullOrEmpty(text))
        {
            throw new InputException($"unknown key '{key}'");
        }

        foreach (var character in text ?? string.Empty)
        {
            if (root.IsDisposed)
                break;

            var known = TryParseKey(character.ToString(), out var typedKey, out _);
            if (known)
                SendKey(root, LibreInputEventKind.KeyDown, typedKey, LibreInputModifiers.None);
            SendText(root, character.ToString());
            if (known)
                SendKey(root, LibreInputEventKind.KeyUp, typedKey, LibreInputModifiers.None);
        }

        return CreateSuccessResult(PortableMode, elementId, key: key, text: text);
    });

    /// <summary>
    /// Holds a key until <c>/actions/keyup</c>. A held modifier applies to the pointer as well, so a Shift+click is
    /// keydown "shift", click, keyup "shift".
    /// </summary>
    protected override Task<object?> TryKeyDownResponseAsync(string key) => HoldKeyAsync(key, down: true);

    protected override Task<object?> TryKeyUpResponseAsync(string key) => HoldKeyAsync(key, down: false);

    private Task<object?> HoldKeyAsync(string key, bool down) => RunInputAsync(() =>
    {
        if (!TryParseKey(key, out var parsed, out var modifiers))
            throw new InputException($"unknown key '{key}'");

        var root = FocusForKeys(null);
        var own = ModifierOf(parsed) is var last and not LibreInputModifiers.None ? last | modifiers : LibreInputModifiers.None;
        if (down)
            _heldModifiers |= own;
        else
            _heldModifiers &= ~own;

        SendKey(root, down ? LibreInputEventKind.KeyDown : LibreInputEventKind.KeyUp, parsed, modifiers);
        return new { ok = true, success = true, mode = PortableMode, key, held = _heldModifiers.ToString() };
    });

    private Control FocusForKeys(string? elementId)
    {
        Control root;
        if (string.IsNullOrWhiteSpace(elementId))
        {
            root = Form.ActiveForm ?? VisibleForms().LastOrDefault() ?? throw new InputException("no visible form");
            ThrowIfBlocked(root);
        }
        else
        {
            var control = _walker.ResolveControlById(elementId) ?? throw new InputException($"element '{elementId}' not found");
            if (!control.Enabled)
                throw new InputException($"element '{elementId}' is disabled");
            root = control.TopLevelControl ?? control;
            ThrowIfBlocked(root);
            GiveWindowFocus(root);
            if (!control.ContainsFocus && control is not Form)
                control.Focus();
            return root;
        }

        GiveWindowFocus(root);
        return root;
    }

    // A window that the system did not activate (a locked session, a test run) has no focused control, and key
    // events would go nowhere.
    private static void GiveWindowFocus(Control root)
    {
        if (!root.ContainsFocus)
            LibreControlHosting.DispatchInput(root, Event(LibreInputEventKind.FocusGained));
    }

    private void Press(PointerTarget target, LibrePointerButton button)
    {
        if (target.Root is Form)
            GiveWindowFocus(target.Root);
        _pressed.RemoveAll(held => held.Button == button);
        _pressed.Add((target.Root, button));
        SendPointer(target, LibreInputEventKind.PointerDown, button);
    }

    private void Release(PointerTarget target, LibrePointerButton button)
    {
        // Forget it first: the handler may close the window, or run a dialog that needs the pointer.
        _pressed.RemoveAll(held => held.Button == button);
        SendPointer(target, LibreInputEventKind.PointerUp, button);
    }

    /// <summary>The held button that a drag-move or release is about: the one it names, or else the last one pressed.</summary>
    private (Control Root, LibrePointerButton Button) FindHeld(LibrePointerButton? button)
    {
        _pressed.RemoveAll(held => held.Root.IsDisposed);
        var index = _pressed.FindLastIndex(held => button is null || held.Button == button);
        return index >= 0
            ? _pressed[index]
            : throw new InputException(button is null ? "no button is held; send /actions/press first" : $"the {button} button is not held; send /actions/press first");
    }

    private void SendPointer(PointerTarget target, LibreInputEventKind kind, LibrePointerButton button = LibrePointerButton.None)
        => Send(target.Root, new LibreInputEvent(
            kind, Environment.TickCount64, _heldModifiers, LibreKey.Unknown, null,
            new LibrePoint(target.Client.X, target.Client.Y), default, button));

    private void SendKey(Control root, LibreInputEventKind kind, LibreKey key, LibreInputModifiers modifiers)
        => Send(root, Event(kind) with { Key = key, Modifiers = _heldModifiers | modifiers });

    private void SendText(Control root, string text)
        => Send(root, Event(LibreInputEventKind.TextInput) with { Text = text, Modifiers = _heldModifiers });

    private static LibreInputEvent Event(LibreInputEventKind kind)
        => new(kind, Environment.TickCount64, LibreInputModifiers.None, LibreKey.Unknown, null, default, default, LibrePointerButton.None);

    // A handler of an earlier event of the same gesture can close the window.
    private static void Send(Control root, in LibreInputEvent inputEvent)
    {
        if (!root.IsDisposed)
            LibreControlHosting.DispatchInput(root, inputEvent);
    }

    private object PointerResult(PointerTarget target, LibrePointerButton button)
    {
        if (target.Root.IsDisposed)
            return new { ok = true, success = true, mode = PortableMode, closed = true };

        var hit = DeepestChildAt(target.Root, target.Client);
        return new
        {
            ok = true,
            success = true,
            mode = PortableMode,
            x = target.Screen.X,
            y = target.Screen.Y,
            button = button.ToString(),
            modifiers = _heldModifiers.ToString(),
            // What is under the pointer afterwards, so a caller can see that it aimed at the right control.
            hit = _walker.IdOf(hit)
        };
    }

    /// <summary>
    /// The window under a point, with popups before forms. A window-relative point belongs to the active form, in
    /// the client coordinates that the tree reports.
    /// </summary>
    private static PointerTarget ResolvePoint(double x, double y, bool global)
    {
        Control? root;
        if (!global)
        {
            root = Form.ActiveForm ?? VisibleForms().LastOrDefault();
        }
        else
        {
            var screen = new Point(Round(x), Round(y));
            root = WinFormsVisualTreeWalker.VisiblePopups().LastOrDefault(popup => Contains(popup, screen))
                ?? (Control?)(Form.ActiveForm is { } active && Contains(active, screen) ? active : null)
                ?? VisibleForms().LastOrDefault(form => Contains(form, screen));
        }

        if (root is null)
            throw new InputException(global ? $"no window of this application is at {x},{y}" : "no visible form");

        ThrowIfBlocked(root);
        return new PointerTarget(root, ToClient(root, x, y, global));
    }

    private PointerTarget ResolveElement(string elementId)
    {
        var target = TryResolveElement(elementId, out var reason) ?? throw new InputException(reason!);
        ThrowIfBlocked(target.Root);
        return target;
    }

    private PointerTarget? TryResolveElement(string elementId, out string? reason)
    {
        if (_walker.ResolveTargetById(elementId) is not { } target)
        {
            reason = $"element '{elementId}' not found";
            return null;
        }

        var root = target.Owner.TopLevelControl ?? target.Owner;
        if (!target.Owner.Visible || target.Bounds.Width <= 0 || target.Bounds.Height <= 0)
        {
            reason = $"element '{elementId}' is not visible";
            return null;
        }

        var center = new Point(target.Bounds.X + (target.Bounds.Width / 2), target.Bounds.Y + (target.Bounds.Height / 2));
        var client = ReferenceEquals(root, target.Owner) ? center : root.PointToClient(target.Owner.PointToScreen(center));
        if (!root.ClientRectangle.Contains(client))
        {
            reason = $"element '{elementId}' is outside of its window; scroll it into view first";
            return null;
        }

        reason = null;
        return new PointerTarget(root, client);
    }

    private static Point ToClient(Control root, double x, double y, bool global)
    {
        var point = new Point(Round(x), Round(y));
        return global ? root.PointToClient(point) : point;
    }

    private static bool Contains(Control root, Point screen) => root.ClientRectangle.Contains(root.PointToClient(screen));

    private static Control DeepestChildAt(Control root, Point client)
    {
        var current = root;
        while (current.GetChildAtPoint(client, GetChildAtPointSkip.Invisible) is { } child)
        {
            client = new Point(client.X - child.Left, client.Y - child.Top);
            current = child;
        }

        return current;
    }

    private static IEnumerable<Form> VisibleForms() => Application.OpenForms.Cast<Form>().Where(form => form.Visible && form.TopLevel);

    /// <summary>The modal dialog that keeps a window from getting input, as the platform would, or null.</summary>
    private static Form? BlockingDialog(Control root)
    {
        if (root is not Form)
            return null;

        // Windows that open after the dialog (its own children) stay usable.
        var forms = VisibleForms().ToList();
        var dialog = forms.FindLastIndex(form => form.Modal);
        return dialog >= 0 && forms.IndexOf((Form)root) < dialog ? forms[dialog] : null;
    }

    private static void ThrowIfBlocked(Control root)
    {
        if (BlockingDialog(root) is { } dialog)
            throw new InputException($"the modal dialog '{(string.IsNullOrEmpty(dialog.Name) ? dialog.Text : dialog.Name)}' is open and blocks this window");
    }

    private static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    private static bool TryParseButton(string? name, out LibrePointerButton button)
    {
        (var known, button) = name?.Trim().ToLowerInvariant() switch
        {
            null or "" or "left" => (true, LibrePointerButton.Primary),
            "right" => (true, LibrePointerButton.Secondary),
            "middle" => (true, LibrePointerButton.Middle),
            _ => (false, LibrePointerButton.None)
        };
        return known;
    }

    private static LibreInputModifiers ModifierOf(LibreKey key) => key switch
    {
        LibreKey.LeftShift or LibreKey.RightShift => LibreInputModifiers.Shift,
        LibreKey.LeftControl or LibreKey.RightControl => LibreInputModifiers.Control,
        LibreKey.LeftAlt or LibreKey.RightAlt => LibreInputModifiers.Alt,
        LibreKey.LeftMeta or LibreKey.RightMeta => LibreInputModifiers.Meta,
        _ => LibreInputModifiers.None
    };

    /// <summary>Reads "Enter", "a", "F2", "ctrl+shift+Home" and the usual aliases.</summary>
    private static bool TryParseKey(string name, out LibreKey key, out LibreInputModifiers modifiers)
    {
        modifiers = LibreInputModifiers.None;
        key = LibreKey.Unknown;
        // The plus sign separates the parts and is a key itself, as in "ctrl++".
        var parts = name.Length == 1 ? [name]
            : name.EndsWith("++", StringComparison.Ordinal) ? [.. name[..^2].Split('+', StringSplitOptions.TrimEntries), "+"]
            : name.Split('+', StringSplitOptions.TrimEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (!TryParseSingleKey(parts[i], out key))
                return false;
            if (i == parts.Length - 1)
                return true;

            var modifier = ModifierOf(key);
            if (modifier == LibreInputModifiers.None)
                return false;
            modifiers |= modifier;
        }

        return false;
    }

    private static bool TryParseSingleKey(string name, out LibreKey key)
    {
        key = LibreKey.Unknown;
        if (name.Length == 0)
            return false;

        if (name.Length == 1 && char.IsAsciiDigit(name[0]))
        {
            key = LibreKey.D0 + (name[0] - '0');
            return true;
        }

        LibreKey? alias = name.ToLowerInvariant() switch
        {
            " " => LibreKey.Space,
            "shift" => LibreKey.LeftShift,
            "ctrl" or "control" => LibreKey.LeftControl,
            "alt" or "option" => LibreKey.LeftAlt,
            "cmd" or "command" or "meta" or "win" => LibreKey.LeftMeta,
            "return" => LibreKey.Enter,
            "esc" => LibreKey.Escape,
            "back" => LibreKey.Backspace,
            "del" => LibreKey.Delete,
            "arrowup" => LibreKey.Up,
            "arrowdown" => LibreKey.Down,
            "arrowleft" => LibreKey.Left,
            "arrowright" => LibreKey.Right,
            "pgup" or "prior" => LibreKey.PageUp,
            "pgdn" or "next" => LibreKey.PageDown,
            "apps" => LibreKey.Menu,
            "," => LibreKey.Comma,
            "." => LibreKey.Period,
            "-" => LibreKey.Minus,
            "=" or "+" => LibreKey.Equal,
            "/" => LibreKey.Slash,
            ";" => LibreKey.Semicolon,
            "'" => LibreKey.Apostrophe,
            _ => null
        };
        key = alias ?? LibreKey.Unknown;
        // Enum.TryParse also accepts numbers, which are not key names.
        return alias is not null
            || (char.IsAsciiLetter(name[0]) && Enum.TryParse(name, ignoreCase: true, out key) && key != LibreKey.Unknown);
    }

    /// <summary>The character that a key types with these modifiers, or null when it types none.</summary>
    private static string? CharacterOf(string key, LibreInputModifiers modifiers)
    {
        if ((modifiers & ~LibreInputModifiers.Shift) != 0)
            return null;

        var name = key.Length == 1 ? key : key[(key.LastIndexOf('+', key.Length - 2) + 1)..];
        if (name.Equals("space", StringComparison.OrdinalIgnoreCase))
            return " ";
        if (name.Length != 1)
            return null;
        // Which character Shift gives with another key depends on the keyboard; such text goes in "text".
        return modifiers == LibreInputModifiers.None ? name : char.IsAsciiLetter(name[0]) ? name.ToUpperInvariant() : name == "+" ? name : null;
    }

    /// <summary>Input that cannot be delivered; the message goes back to the caller.</summary>
    private sealed class InputException(string message) : Exception(message);

    private static Task<object?> Failure(string reason)
        => Task.FromResult<object?>(new { ok = false, success = false, mode = PortableMode, reason });

    /// <summary>
    /// Runs input on the UI thread. An exception from the application's own handler is reported instead of being
    /// passed to <see cref="Application.ThreadException"/>, so the caller sees what its input caused.
    /// </summary>
    private static async Task<object?> RunInputAsync(Func<object?> action)
    {
        var running = InvokeOnUiThread(() =>
        {
            try
            {
                return action();
            }
            catch (InputException exception)
            {
                return new { ok = false, success = false, mode = PortableMode, reason = exception.Message };
            }
            catch (Exception exception)
            {
                return new { ok = false, success = false, mode = PortableMode, reason = "the application's handler threw", exception = exception.ToString() };
            }
        });

        if (await Task.WhenAny(running, Task.Delay(HandlerTimeout)).ConfigureAwait(false) == running)
            return await running.ConfigureAwait(false);

        return new
        {
            ok = true,
            success = true,
            mode = PortableMode,
            pending = true,
            note = "The handler is still running, for example because it opened a modal dialog."
        };
    }
}
#endif
