using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Aprillz.MewUI;
using Aprillz.MewUI.Controls;
using Microsoft.Maui.DevFlow.Agent.Core;
using LeXtudio.DevFlow.Agent.Core;

namespace LeXtudio.DevFlow.Agent.MewUI;

public sealed class MewUIAgentService : DevFlowAgentServiceBase
{
    private readonly MewUIVisualTreeWalker _treeWalker = new();

    public MewUIAgentService(AgentOptions? options = null)
        : base(options)
    {
    }

    protected override string AgentId => "LeXtudio.DevFlow.Agent";
    protected override string AgentName => "LeXtudio.DevFlow.Agent";
    protected override string FrameworkName => "mewui";
    protected override object GetCapabilities() => new
    {
        screenshots = true,
        elementScreenshots = true,
        selectorScreenshots = false,
        tap = true,
        scroll = true,
        structuredErrors = true,
        appTheme = true,
        webview = false,
        webviewCdp = false,
        multiWindow = true
    };

    protected override Task<object?> GetThemeAsync()
    {
        if (!Application.IsRunning)
            return Task.FromResult<object?>(null);

        var app = Application.Current;
        object? result = null;
        InvokeOnUiThread(app, () => result = BuildThemePayload(app));
        return Task.FromResult(result);
    }

    protected override Task<object?> SetThemeAsync(string theme)
    {
        if (!Application.IsRunning)
            return Task.FromResult<object?>(null);

        if (!TryParseTheme(theme, out var variant))
            return Task.FromResult<object?>(null);

        var app = Application.Current;
        object? result = null;
        InvokeOnUiThread(app, () =>
        {
            app.SetThemeMode(variant);
            result = BuildThemePayload(app);
        });

        return Task.FromResult(result);
    }

    private static object BuildThemePayload(Application app)
    {
        var userAppTheme = NormalizeTheme(app.ThemeMode);
        var requestedTheme = app.Theme.IsDark ? "dark" : "light";
        var effectiveTheme = userAppTheme == "system" ? requestedTheme : userAppTheme;

        return new
        {
            theme = effectiveTheme,
            requestedTheme,
            userAppTheme,
            effectiveTheme,
            supportedThemes = new[] { "light", "dark", "system" }
        };
    }

    private static bool TryParseTheme(string input, out ThemeVariant theme)
    {
        switch (input.Trim().ToLowerInvariant())
        {
            case "light":
                theme = ThemeVariant.Light;
                return true;
            case "dark":
                theme = ThemeVariant.Dark;
                return true;
            case "system":
                theme = ThemeVariant.System;
                return true;
            default:
                theme = ThemeVariant.System;
                return false;
        }
    }

    private static string NormalizeTheme(ThemeVariant theme) => theme switch
    {
        ThemeVariant.Light => "light",
        ThemeVariant.Dark => "dark",
        _ => "system"
    };

    protected override Task<string?> GetApplicationNameAsync()
    {
        if (!Application.IsRunning)
            return Task.FromResult<string?>(null);

        return Task.FromResult(Application.Current?.GetType().Name);
    }

    protected override Task<List<ElementInfo>> BuildTreeAsync()
    {
        if (!Application.IsRunning)
            return Task.FromResult(new List<ElementInfo>());

        var app = Application.Current;
        if (app == null)
            return Task.FromResult(new List<ElementInfo>());

        var result = default(List<ElementInfo>);
        InvokeOnUiThread(app, () => result = _treeWalker.WalkTree());
        return Task.FromResult(result!);
    }

    protected override Task<ElementInfo?> FindElementAsync(string id)
    {
        if (!Application.IsRunning)
            return Task.FromResult<ElementInfo?>(null);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult<ElementInfo?>(null);

        var result = default(ElementInfo?);
        InvokeOnUiThread(app, () => result = _treeWalker.FindElementById(id));
        return Task.FromResult(result);
    }

    protected override Task<List<ElementInfo>> QueryElementsAsync(string? type = null, string? automationId = null, string? text = null, int maxResults = 50, int maxDepth = 24)
    {
        if (!Application.IsRunning)
            return Task.FromResult(new List<ElementInfo>());

        var app = Application.Current;
        if (app == null)
            return Task.FromResult(new List<ElementInfo>());

        List<ElementInfo> result = [];
        InvokeOnUiThread(app, () =>
        {
            var roots = _treeWalker.WalkTree();
            var all = new List<ElementInfo>();
            foreach (var root in roots)
                Flatten(root, all);

            result = all.Where(e =>
                    (string.IsNullOrWhiteSpace(type) || string.Equals(e.Type, type, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrWhiteSpace(automationId) || string.Equals(e.AutomationId, automationId, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrWhiteSpace(text) || (e.Text?.Contains(text, StringComparison.OrdinalIgnoreCase) == true)))
                .ToList();
        });

        return Task.FromResult(result);
    }

    protected override Task<byte[]?> CaptureScreenshotAsync(string? elementId = null, string? selector = null)
    {
        if (!Application.IsRunning)
            return Task.FromResult<byte[]?>(null);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult<byte[]?>(null);

        var result = default(byte[]?);
        InvokeOnUiThread(app, () => result = CaptureScreenshotOnUiThread(elementId));
        return Task.FromResult(result);
    }

    protected override Task<bool> TryTapAsync(string elementId)
    {
        if (!Application.IsRunning)
            return Task.FromResult(false);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult(false);

        var result = false;
        InvokeOnUiThread(app, () => result = TryTap(elementId));
        return Task.FromResult(result);
    }

    protected override Task<object?> TryTapResponseAsync(string elementId)
    {
        if (!Application.IsRunning)
            return Task.FromResult<object?>(null);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult<object?>(null);

        object? result = null;
        InvokeOnUiThread(app, () =>
        {
            var target = _treeWalker.FindElementObjectById(elementId);
            if (target == null)
                return;

            result = ActionSimulationExecutor.Execute(
                () => WindowsNativeActions.TryTap(target, TryGetWindowsScreenPoint, _ => CanAppReceiveNativeInput()) ? CreateSuccessResult(SimulationModes.Native, elementId) : null,
                () => TryInvokeOnElement(target) ? CreateSuccessResult(SimulationModes.Reflection, elementId) : null);
        });
        return Task.FromResult(result);
    }

    protected override Task<bool> TryScrollAsync(string elementId, double deltaX, double deltaY)
    {
        if (!Application.IsRunning)
            return Task.FromResult(false);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult(false);

        var result = false;
        InvokeOnUiThread(app, () => result = TryScroll(elementId, deltaX, deltaY));
        return Task.FromResult(result);
    }

    protected override Task<object?> TryScrollResponseAsync(string elementId, double deltaX, double deltaY)
    {
        if (!Application.IsRunning)
            return Task.FromResult<object?>(null);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult<object?>(null);

        object? result = null;
        InvokeOnUiThread(app, () =>
        {
            if (TryScroll(elementId, deltaX, deltaY))
                result = CreateSuccessResult(SimulationModes.Semantic, elementId, deltaX: deltaX, deltaY: deltaY);
        });
        return Task.FromResult(result);
    }

    protected override Task<bool> TryFillAsync(string elementId, string text)
    {
        if (!Application.IsRunning)
            return Task.FromResult(false);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult(false);

        var result = false;
        InvokeOnUiThread(app, () =>
        {
            var target = _treeWalker.FindElementObjectById(elementId);
            result = target != null && TrySetTextValue(target, text);
        });
        return Task.FromResult(result);
    }

    private static Task<bool> OnUIThread(Func<bool> check)
    {
        var answer = true;
        if (Application.IsRunning && Application.Current is { } app)
            InvokeOnUiThread(app, () => answer = check());
        return Task.FromResult(answer);
    }

    protected override Task<object?> TryFillResponseAsync(string elementId, string text)
    {
        if (!Application.IsRunning)
            return Task.FromResult<object?>(null);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult<object?>(null);

        object? result = null;
        InvokeOnUiThread(app, () =>
        {
            var target = _treeWalker.FindElementObjectById(elementId);
            if (target == null)
                return;

            result = ActionSimulationExecutor.Execute(
                () => WindowsNativeActions.TryTextInput(target, TryGetWindowsScreenPoint, text, replace: true, _ => CanAppReceiveNativeInput()) ? CreateSuccessResult(SimulationModes.Native, elementId, text: text) : null,
                () => TrySetTextValue(target, text) ? CreateSuccessResult(SimulationModes.PropertyMutation, elementId, text: text) : null);
        });
        return WindowsNativeActions.WhenHandledAsync(Task.FromResult(result), OnUIThread);
    }

    protected override Task<bool> TryClearAsync(string elementId)
    {
        return TryFillAsync(elementId, string.Empty);
    }

    protected override Task<object?> TryClearResponseAsync(string elementId)
        => TryFillResponseAsync(elementId, string.Empty);

    protected override Task<bool> TryFocusAsync(string elementId)
    {
        if (!Application.IsRunning)
            return Task.FromResult(false);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult(false);

        var result = false;
        InvokeOnUiThread(app, () =>
        {
            var target = _treeWalker.FindElementObjectById(elementId);
            if (target is Control control)
            {
                control.Focus();
                result = true;
                return;
            }

            var focusMethod = target?.GetType().GetMethod("Focus", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (focusMethod != null)
            {
                var focusResult = focusMethod.Invoke(target, null);
                result = focusResult is bool focused ? focused : true;
            }
        });
        return Task.FromResult(result);
    }

    protected override Task<object?> TryFocusResponseAsync(string elementId)
    {
        if (!Application.IsRunning)
            return Task.FromResult<object?>(null);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult<object?>(null);

        object? result = null;
        InvokeOnUiThread(app, () =>
        {
            var target = _treeWalker.FindElementObjectById(elementId);
            if (target != null && WindowsNativeActions.TryTap(target, TryGetWindowsScreenPoint, _ => CanAppReceiveNativeInput()))
            {
                result = CreateSuccessResult(SimulationModes.Native, elementId);
                return;
            }

            if (target is Control control)
            {
                control.Focus();
                result = CreateSuccessResult(SimulationModes.Semantic, elementId);
                return;
            }

            var focusMethod = target?.GetType().GetMethod("Focus", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (focusMethod != null)
            {
                var focusValue = focusMethod.Invoke(target, null);
                var focused = focusValue is bool boolResult ? boolResult : true;
                if (focused)
                    result = CreateSuccessResult(SimulationModes.Semantic, elementId);
            }
        });
        return Task.FromResult(result);
    }

    protected override Task<object?> TryKeyAsync(string? elementId, string? key, string? text)
    {
        if (!Application.IsRunning)
            return Task.FromResult<object?>(null);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult<object?>(null);

        object? result = null;
        InvokeOnUiThread(app, () =>
        {
            var keyValue = key ?? text ?? string.Empty;
            var normalized = keyValue.Trim().ToLowerInvariant();
            var insertText = text ?? (keyValue.Length == 1 ? keyValue : null);

            if (string.IsNullOrWhiteSpace(elementId))
            {
                result = CreateSuccessResult(SimulationModes.Semantic, elementId, key: keyValue, text: text);
                return;
            }

            var target = _treeWalker.FindElementObjectById(elementId);
            if (target == null)
                return;

            var current = ReadStringProperty(target, "Text") ?? ReadStringProperty(target, "Value") ?? string.Empty;

            if (WindowsNativeActions.TryKeyInput(target, TryGetWindowsScreenPoint, normalized, insertText, _ => CanAppReceiveNativeInput()))
            {
                result = CreateSuccessResult(SimulationModes.Native, elementId, key: keyValue, text: text);
                return;
            }

            if (normalized is "backspace" or "delete")
            {
                var next = current.Length > 0 ? current[..^1] : string.Empty;
                if (TrySetTextValue(target, next))
                    result = CreateSuccessResult(SimulationModes.PropertyMutation, elementId, key: keyValue, text: text);
                return;
            }

            if (normalized is "enter" or "return")
            {
                result = CreateSuccessResult(SimulationModes.Semantic, elementId, key: keyValue, text: text);
                return;
            }

            if (!string.IsNullOrEmpty(insertText) && TrySetTextValue(target, current + insertText))
                result = CreateSuccessResult(SimulationModes.PropertyMutation, elementId, key: keyValue, text: text);
        });

        return WindowsNativeActions.WhenHandledAsync(Task.FromResult(result), OnUIThread);
    }

    protected override Task<bool> TryBackAsync()
    {
        if (!Application.IsRunning)
            return Task.FromResult(false);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult(false);

        var result = false;
        InvokeOnUiThread(app, () =>
        {
            var windows = app.AllWindows;
            if (windows.Count > 1)
            {
                var top = windows[^1];
                top.Close();
                result = true;
            }
        });

        return Task.FromResult(result);
    }

    protected override Task<object?> TryBackResponseAsync()
    {
        if (!Application.IsRunning)
            return Task.FromResult<object?>(null);

        var app = Application.Current;
        if (app == null)
            return Task.FromResult<object?>(null);

        object? result = null;
        InvokeOnUiThread(app, () =>
        {
            var windows = app.AllWindows;
            if (windows.Count > 1)
            {
                var top = windows[^1];
                top.Close();
                result = CreateSuccessResult(SimulationModes.Semantic);
            }
        });

        return Task.FromResult(result);
    }

    private static bool TrySetTextValue(object target, string text)
    {
        var type = target.GetType();
        var textProperty = type.GetProperty("Text", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        if (textProperty?.CanWrite == true && textProperty.PropertyType == typeof(string))
        {
            textProperty.SetValue(target, text);
            return true;
        }

        var valueProperty = type.GetProperty("Value", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        if (valueProperty?.CanWrite == true && valueProperty.PropertyType == typeof(string))
        {
            valueProperty.SetValue(target, text);
            return true;
        }

        return false;
    }

    private static readonly TimeSpan UiThreadTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread, failing instead of waiting forever.
    /// </summary>
    /// <remarks>
    /// Dispatcher.Invoke has no timeout. On a macOS CI runner the queued work item was seen to never run,
    /// which left the HTTP request hanging until the client gave up after 100 seconds. A bounded wait turns
    /// that into a prompt error the caller can see and retry.
    /// </remarks>
    private static void InvokeOnUiThread(Application app, Action action)
    {
        var dispatcher = app.Dispatcher
            ?? throw new InvalidOperationException("The MewUI application has no dispatcher.");
        if (dispatcher.IsOnUIThread)
        {
            action();
            return;
        }

        Exception? failure = null;
        // Not disposed: after a timeout the work item may still run later and signal it.
        var done = new System.Threading.ManualResetEventSlim(false);
        dispatcher.BeginInvoke(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                done.Set();
            }
        });

        if (!done.Wait(UiThreadTimeout))
        {
            throw new TimeoutException($"The MewUI UI thread did not run the queued work within {UiThreadTimeout.TotalSeconds:0} seconds.");
        }

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>
    /// Whether synthetic input can reach the app window; see the WinForms agent for why this matters.
    /// </summary>
    /// <remarks>
    /// Checks the window that owns the coordinates rather than the element: the element may not be realized
    /// yet, while the window decides where input is delivered.
    /// </remarks>
    private static bool CanAppReceiveNativeInput()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var window = Application.Current?.AllWindows.FirstOrDefault(w => w.Handle != 0);
        return window is not null && WindowsNativeInput.IsForegroundWindow(window.Handle);
    }

    private static WindowsScreenPoint? TryGetWindowsScreenPoint(object target)
    {
        if (!OperatingSystem.IsWindows() || target is not Element element)
            return null;

        var window = Application.Current?.AllWindows.FirstOrDefault(w => w.Handle != 0);
        if (window == null)
            return null;

        var bounds = element.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return null;

        var center = new Point(bounds.X + (bounds.Width / 2d), bounds.Y + (bounds.Height / 2d));
        var screenPoint = window.ClientToScreen(center);
        return new WindowsScreenPoint((int)Math.Round(screenPoint.X), (int)Math.Round(screenPoint.Y));
    }

    private static string? ReadStringProperty(object target, string propertyName)
    {
        var property = target.GetType().GetProperty(propertyName, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        return property?.PropertyType == typeof(string) ? property.GetValue(target) as string : null;
    }

    private bool TryTap(string elementId)
    {
        var target = _treeWalker.FindElementObjectById(elementId);
        if (target == null)
            return false;

        return TryInvokeOnElement(target);
    }

    private bool TryScroll(string elementId, double deltaX, double deltaY)
    {
        var target = _treeWalker.FindElementObjectById(elementId);
        if (target == null)
            return false;

        var scrollViewer = FindScrollViewer(target);
        if (scrollViewer == null)
            return false;

        var offsetX = scrollViewer.HorizontalOffset;
        var offsetY = scrollViewer.VerticalOffset;
        scrollViewer.SetScrollOffsets(Math.Max(0, offsetX + deltaX), Math.Max(0, offsetY + deltaY));
        return true;
    }

    private static bool TryInvokeOnElement(object target)
    {
        if (target is not Control control)
            return false;

        control.Focus();
        var type = target.GetType();

        var raiseClick = type.GetMethod("RaiseClick", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        if (raiseClick != null)
        {
            try
            {
                raiseClick.Invoke(target, null);
                return true;
            }
            catch
            {
            }
        }

        var onClick = type.GetMethod("OnClick", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        if (onClick != null)
        {
            try
            {
                onClick.Invoke(target, null);
                return true;
            }
            catch
            {
            }
        }

        var clickEvent = type.GetEvent("Click", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        if (clickEvent != null)
        {
            var field = type.GetField("Click", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.FlattenHierarchy);
            if (field != null)
            {
                var handler = field.GetValue(target) as Delegate;
                if (handler != null)
                {
                    handler.DynamicInvoke();
                    return true;
                }
            }
        }

        return true;
    }

    private static void Flatten(ElementInfo element, List<ElementInfo> list)
    {
        list.Add(element);
        if (element.Children == null)
            return;
        foreach (var child in element.Children)
            Flatten(child, list);
    }

    private static ScrollViewer? FindScrollViewer(object element)
    {
        var current = element;
        while (current != null)
        {
            if (current is ScrollViewer viewer)
                return viewer;

            current = GetPropertyValue(current, "Parent");
        }

        return null;
    }

    private static object? GetPropertyValue(object target, string propertyName)
    {
        if (target == null)
            return null;

        var property = target.GetType().GetProperty(propertyName, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        return property?.GetValue(target);
    }

    private static byte[]? CapturePrimaryWindowScreenshot()
    {
        var window = Application.Current.AllWindows.FirstOrDefault(w => w.Handle != 0);
        if (window == null)
            return null;

        if (OperatingSystem.IsWindows())
            return CaptureWindow(window.Handle);

        if (OperatingSystem.IsLinux())
            return CaptureX11Window(window);

        if (OperatingSystem.IsMacOS())
            return CaptureMacOSWindow(window);

        return null;
    }

    private byte[]? CaptureScreenshotOnUiThread(string? elementId)
    {
        if (!string.IsNullOrWhiteSpace(elementId))
        {
            var target = _treeWalker.FindElementObjectById(elementId);
            if (target is Element element)
            {
                var bytes = CaptureElementScreenshot(element);
                if (bytes != null)
                    return bytes;
            }
        }

        return CapturePrimaryWindowScreenshot();
    }

    private static byte[]? CaptureElementScreenshot(Element element)
    {
        var window = Application.Current?.AllWindows.FirstOrDefault(w => w.Handle != 0);
        if (window == null)
            return null;

        var windowPng = CapturePrimaryWindowScreenshot();
        if (windowPng == null)
            return null;

        var bounds = element.Bounds;
        var x = (int)Math.Floor(bounds.X);
        var y = (int)Math.Floor(bounds.Y);
        var width = (int)Math.Ceiling(bounds.Width);
        var height = (int)Math.Ceiling(bounds.Height);
        if (width <= 0 || height <= 0)
            return null;

        return CropPng(windowPng, x, y, width, height);
    }

    private static byte[]? CropPng(byte[] windowPng, int x, int y, int width, int height)
    {
        try
        {
            using var source = new System.Drawing.Bitmap(new MemoryStream(windowPng));
            if (x < 0 || y < 0 || x >= source.Width || y >= source.Height)
                return null;

            var cropWidth = Math.Min(width, source.Width - x);
            var cropHeight = Math.Min(height, source.Height - y);
            if (cropWidth <= 0 || cropHeight <= 0)
                return null;

            using var cropped = source.Clone(new System.Drawing.Rectangle(x, y, cropWidth, cropHeight), source.PixelFormat);
            using var ms = new MemoryStream();
            cropped.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? CaptureX11Window(Window window)
    {
        var clientSize = window.ClientSize;
        if (clientSize.Width <= 0 || clientSize.Height <= 0)
            return null;

        var screenPosition = window.ClientToScreen(new Point(0, 0));
        var width = (int)Math.Max(1, Math.Round(clientSize.Width));
        var height = (int)Math.Max(1, Math.Round(clientSize.Height));
        return CaptureX11Region((int)Math.Round(screenPosition.X), (int)Math.Round(screenPosition.Y), width, height);
    }

    private static byte[]? CaptureMacOSWindow(Window window)
    {
        var clientSize = window.ClientSize;
        if (clientSize.Width <= 0 || clientSize.Height <= 0)
            return null;

        // window.Handle is an NSView (content view), not NSWindow.
        // Call [view window] to get the NSWindow, then windowNumber for the CGWindowID.
        var nsView = window.Handle;
        var nsWindow = nsView != 0 ? objc_msgSend_ret(nsView, sel_registerName("window")) : 0;
        uint cgWindowId = nsWindow != 0
            ? (uint)objc_msgSend_int(nsWindow, sel_registerName("windowNumber"))
            : 0u;

        // screencapture -l <windowId> correctly handles Metal/custom-rendered windows
        // that CGWindowListCreateImage/FromArray return blank for.
        if (cgWindowId != 0)
        {
            var tmp = System.IO.Path.GetTempFileName() + ".png";
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("screencapture",
                    $"-l {cgWindowId} -x \"{tmp}\"")
                {
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                using var proc = System.Diagnostics.Process.Start(psi);
                proc?.WaitForExit(5000);
                if (System.IO.File.Exists(tmp))
                {
                    var bytes = System.IO.File.ReadAllBytes(tmp);
                    if (bytes.Length > 0)
                        return bytes;
                }
            }
            finally
            {
                if (System.IO.File.Exists(tmp))
                    System.IO.File.Delete(tmp);
            }
        }

        // Fallback: screen region composite (works when window is on top)
        var screenPosition = window.ClientToScreen(new Point(0, 0));
        var bounds = new CGRect(screenPosition.X, screenPosition.Y, clientSize.Width, clientSize.Height);
        var image = CGWindowListCreateImage(bounds, CGWindowListOption.OnScreenOnly, 0, CGWindowImageOption.BestResolution);
        if (image == IntPtr.Zero)
            return null;

        try
        {
            return EncodePngFromCGImage(image);
        }
        finally
        {
            CGImageRelease(image);
        }
    }

    private static byte[]? EncodePngFromCGImage(IntPtr cgImage)
    {
        var pngType = CFStringCreateWithCString(IntPtr.Zero, "public.png", CFStringEncoding.Utf8);
        if (pngType == IntPtr.Zero)
            return null;

        var data = CFDataCreateMutable(IntPtr.Zero, 0);
        if (data == IntPtr.Zero)
        {
            CFRelease(pngType);
            return null;
        }

        var destination = CGImageDestinationCreateWithData(data, pngType, 1, IntPtr.Zero);
        if (destination == IntPtr.Zero)
        {
            CFRelease(data);
            CFRelease(pngType);
            return null;
        }

        CGImageDestinationAddImage(destination, cgImage, IntPtr.Zero);
        if (!CGImageDestinationFinalize(destination))
        {
            CFRelease(destination);
            CFRelease(data);
            CFRelease(pngType);
            return null;
        }

        var length = CFDataGetLength(data);
        var bytes = CFDataGetBytePtr(data);
        if (bytes == IntPtr.Zero || length <= 0)
        {
            CFRelease(destination);
            CFRelease(data);
            CFRelease(pngType);
            return null;
        }

        var result = new byte[(int)length];
        Marshal.Copy(bytes, result, 0, result.Length);

        CFRelease(destination);
        CFRelease(data);
        CFRelease(pngType);
        return result;
    }

    private static byte[]? CaptureX11Region(int x, int y, int width, int height)
    {
        var display = XOpenDisplay(nint.Zero);
        if (display == nint.Zero)
            return null;

        try
        {
            var screen = XDefaultScreen(display);
            var root = XRootWindow(display, screen);
            var image = XGetImage(display, root, x, y, (uint)width, (uint)height, AllPlanes, ZPixmap);
            if (image == nint.Zero)
                return null;

            try
            {
                var pixelData = new byte[width * height * 4];
                for (var row = 0; row < height; row++)
                {
                    for (var col = 0; col < width; col++)
                    {
                        var pixel = XGetPixel(image, col, row);
                        var index = (row * width + col) * 4;
                        pixelData[index + 0] = (byte)((pixel >> 16) & 0xFF);
                        pixelData[index + 1] = (byte)((pixel >> 8) & 0xFF);
                        pixelData[index + 2] = (byte)(pixel & 0xFF);
                        pixelData[index + 3] = 0xFF;
                    }
                }

                return EncodePng(width, height, pixelData);
            }
            finally
            {
                XDestroyImage(image);
            }
        }
        finally
        {
            XCloseDisplay(display);
        }
    }

    private static byte[] EncodePng(int width, int height, byte[] rgba)
    {
        const int bytesPerPixel = 4;
        var pngSignature = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        using var output = new MemoryStream();
        output.Write(pngSignature, 0, pngSignature.Length);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WritePngChunk(output, "IHDR", ihdr);

        var raw = new byte[(width * bytesPerPixel + 1) * height];
        for (var row = 0; row < height; row++)
        {
            var rowStart = row * (width * bytesPerPixel + 1);
            raw[rowStart] = 0;
            Buffer.BlockCopy(rgba, row * width * bytesPerPixel, raw, rowStart + 1, width * bytesPerPixel);
        }

        using var idatStream = new MemoryStream();
        using (var deflate = new DeflateStream(idatStream, CompressionLevel.Fastest, true))
        {
            deflate.Write(raw);
        }

        WritePngChunk(output, "IDAT", idatStream.ToArray());
        WritePngChunk(output, "IEND", ReadOnlySpan<byte>.Empty);
        return output.ToArray();
    }

    private static void WritePngChunk(Stream output, string type, ReadOnlySpan<byte> data)
    {
        var typeBytes = Encoding.ASCII.GetBytes(type);
        var lengthBytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lengthBytes, data.Length);
        output.Write(lengthBytes, 0, lengthBytes.Length);
        output.Write(typeBytes, 0, typeBytes.Length);
        output.Write(data);

        var crc = ComputeCrc(typeBytes, data);
        var crcBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes, 0, crcBytes.Length);
    }

    private static uint ComputeCrc(ReadOnlySpan<byte> typeBytes, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in typeBytes)
            crc = (crc >> 8) ^ CrcTable[(crc ^ b) & 0xFF];
        foreach (var b in data)
            crc = (crc >> 8) ^ CrcTable[(crc ^ b) & 0xFF];
        return crc ^ 0xFFFFFFFFu;
    }

    private static readonly uint[] CrcTable = CreateCrcTable();

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var c = i;
            for (var j = 0; j < 8; j++)
            {
                if ((c & 1) != 0)
                    c = 0xEDB88320u ^ (c >> 1);
                else
                    c >>= 1;
            }
            table[i] = c;
        }
        return table;
    }

    private static byte[]? CaptureWindow(nint hwnd)
    {
        if (!GetWindowRect(hwnd, out var rect))
            return null;

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
            return null;

        using var bitmap = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var graphics = System.Drawing.Graphics.FromImage(bitmap);
        var hdc = graphics.GetHdc();

        try
        {
            if (!PrintWindow(hwnd, hdc, 0))
            {
                var windowDc = GetWindowDC(hwnd);
                if (windowDc == IntPtr.Zero)
                    return null;

                try
                {
                    BitBlt(hdc, 0, 0, width, height, windowDc, 0, 0, TernaryRasterOperations.SRCCOPY);
                }
                finally
                {
                    ReleaseDC(hwnd, windowDc);
                }
            }
        }
        finally
        {
            graphics.ReleaseHdc(hdc);
        }

        using var ms = new MemoryStream();
        bitmap.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return ms.ToArray();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetWindowDC(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(nint hWnd, IntPtr hDC);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PrintWindow(nint hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, TernaryRasterOperations dwRop);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", CharSet = CharSet.Ansi)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr alloc, string cStr, CFStringEncoding encoding);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern IntPtr CFDataCreateMutable(IntPtr allocator, nint capacity);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(IntPtr cf);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern IntPtr CFDataGetBytePtr(IntPtr theData);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern nint CFDataGetLength(IntPtr theData);

    [DllImport("/System/Library/Frameworks/ImageIO.framework/ImageIO")]
    private static extern IntPtr CGImageDestinationCreateWithData(IntPtr data, IntPtr type, nint count, IntPtr options);

    [DllImport("/System/Library/Frameworks/ImageIO.framework/ImageIO")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CGImageDestinationAddImage(IntPtr destination, IntPtr image, IntPtr properties);

    [DllImport("/System/Library/Frameworks/ImageIO.framework/ImageIO")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CGImageDestinationFinalize(IntPtr destination);

    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern IntPtr CGWindowListCreateImage(CGRect screenBounds, CGWindowListOption listOption, uint windowID, CGWindowImageOption imageOption);

    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern IntPtr CGWindowListCreateImageFromArray(CGRect screenBounds, IntPtr windowArray, CGWindowImageOption imageOption);

    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static extern void CGImageRelease(IntPtr image);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern IntPtr CFNumberCreate(IntPtr allocator, CFNumberType theType, ref uint valuePtr);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern IntPtr CFArrayCreate(IntPtr allocator, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] values, nint numValues, IntPtr callBacks);

    private enum CGWindowListOption : uint
    {
        OnScreenOnly = 1,
    }

    [Flags]
    private enum CGWindowImageOption : uint
    {
        BestResolution = 1 << 2,
    }

    private enum CFNumberType : int
    {
        SInt32 = 3,
    }

    private enum CFStringEncoding : uint
    {
        Utf8 = 0x08000100,
    }

    [DllImport("libX11.so.6")]
    private static extern nint XOpenDisplay(nint displayName);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(nint display);

    [DllImport("libX11.so.6")]
    private static extern int XDefaultScreen(nint display);

    [DllImport("libX11.so.6")]
    private static extern nint XRootWindow(nint display, int screenNumber);

    [DllImport("libX11.so.6")]
    private static extern nint XGetImage(nint display, nint drawable, int x, int y, uint width, uint height, ulong planeMask, int format);

    [DllImport("libX11.so.6")]
    private static extern ulong XGetPixel(nint ximage, int x, int y);

    [DllImport("libX11.so.6")]
    private static extern int XDestroyImage(nint ximage);

    private const ulong AllPlanes = 0xFFFFFFFFFFFFFFFFul;
    private const int ZPixmap = 2;

    private enum TernaryRasterOperations : uint
    {
        SRCCOPY = 0x00CC0020u,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern nint sel_registerName(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern nint objc_msgSend_ret(nint receiver, nint selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern int objc_msgSend_int(nint receiver, nint selector);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CGRect
    {
        public readonly double X;
        public readonly double Y;
        public readonly double Width;
        public readonly double Height;

        public CGRect(double x, double y, double width, double height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

    }
}
