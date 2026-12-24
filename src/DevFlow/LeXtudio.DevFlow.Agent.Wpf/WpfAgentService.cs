using System.Runtime.Versioning;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.ComponentModel;
using System.Windows;
using Automation = System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Maui.DevFlow.Agent.Core;
using LeXtudio.DevFlow.Agent.Core;

namespace LeXtudio.DevFlow.Agent.Wpf;

public sealed class WpfAgentService : DevFlowAgentServiceBase
{
    private readonly WpfVisualTreeWalker _treeWalker = new();
    private string _themeOverride = "system";

    public WpfAgentService(AgentOptions? options = null)
#if LIBREWPF
        : this(options ?? new AgentOptions(), new Rendering.RenderingInspector())
    {
    }

    // The base constructor registers the routes of every extension, so the inspector must be in the options before it runs.
    private WpfAgentService(AgentOptions options, Rendering.RenderingInspector inspector)
        : base(inspector.AddTo(options))
    {
        inspector.Attach(_treeWalker, DispatchToApplicationAsync);
    }

    protected override Microsoft.Maui.DevFlow.Agent.Core.Profiling.IProfilerCollector CreateProfilerCollector()
        => new Microsoft.Maui.DevFlow.Agent.Core.Profiling.RuntimeProfilerCollector(
            new Rendering.RenderedFrameStats(Rendering.RenderingRecorder.Shared));
#else
        : base(options)
    {
    }
#endif

    protected override string AgentId => "LeXtudio.DevFlow.Agent";
    protected override string AgentName => "LeXtudio.DevFlow.Agent";
    protected override string FrameworkName => "wpf";
    protected override object GetCapabilities()
    {
        // Microsoft.Web.WebView2 has no macOS or Linux runtime. This agent also backs LibreWPF, which runs
        // on those platforms, so report the WebView surface only where it can actually exist instead of
        // claiming support and then returning no contexts.
        var webViewAvailable = OperatingSystem.IsWindows();

        return new
        {
            screenshots = true,
            elementScreenshots = true,
            selectorScreenshots = true,
            tap = true,
            scroll = true,
            drag = true,
            structuredErrors = true,
            appTheme = true,
            webview = webViewAvailable,
            webviewCdp = webViewAvailable,
            multiWindow = true
        };
    }

    protected override Task<object?> GetThemeAsync()
        => Application.Current?.Dispatcher.InvokeAsync<object?>(BuildThemePayload).Task ?? Task.FromResult<object?>(null);

    protected override Task<object?> SetThemeAsync(string theme)
    {
        return Application.Current?.Dispatcher.InvokeAsync<object?>(() =>
        {
            var app = Application.Current;
            if (app == null)
                return null;

            var normalized = theme.Trim().ToLowerInvariant();
            if (normalized is not ("light" or "dark" or "system"))
                return null;

            TryWriteThemeProperty(app, "ThemeMode", normalized);
            _themeOverride = normalized;

            return BuildThemePayload();
        }).Task ?? Task.FromResult<object?>(null);
    }

    private object? BuildThemePayload()
    {
        var app = Application.Current;
        if (app == null)
            return null;

        var hasThemeMode = app.GetType().GetProperty("ThemeMode", BindingFlags.Public | BindingFlags.Instance) != null;
        var reportedTheme = hasThemeMode ? ReadThemeProperty(app, "ThemeMode") : "system";
        var requestedTheme = _themeOverride == "system" ? reportedTheme : _themeOverride;
        var userAppTheme = _themeOverride;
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

    private static string ReadThemeProperty(Application app, string propertyName)
    {
        var prop = app.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        var value = prop?.GetValue(app)?.ToString();
        return value?.ToLowerInvariant() switch
        {
            "light" => "light",
            "dark" => "dark",
            "system" => "system",
            "none" => "system",
            _ => "system"
        };
    }

    private static bool TryWriteThemeProperty(Application app, string propertyName, string theme)
    {
        var prop = app.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        if (prop?.CanWrite != true)
            return false;

        var targetName = theme switch
        {
            "light" => "Light",
            "dark" => "Dark",
            _ => "System"
        };

        if (prop.PropertyType.IsEnum)
        {
            var resolved = Enum.GetNames(prop.PropertyType).FirstOrDefault(n => string.Equals(n, targetName, StringComparison.OrdinalIgnoreCase));
            if (resolved == null)
                return false;
            prop.SetValue(app, Enum.Parse(prop.PropertyType, resolved));
            return true;
        }

        var staticTheme = prop.PropertyType.GetProperty(targetName, BindingFlags.Public | BindingFlags.Static);
        if (staticTheme != null && staticTheme.PropertyType == prop.PropertyType)
        {
            prop.SetValue(app, staticTheme.GetValue(null));
            return true;
        }

        var converter = TypeDescriptor.GetConverter(prop.PropertyType);
        if (converter != null && converter.CanConvertFrom(typeof(string)))
        {
            var converted = converter.ConvertFromInvariantString(targetName);
            if (converted != null)
            {
                prop.SetValue(app, converted);
                return true;
            }
        }

        return false;
    }

    protected override Task<string?> GetApplicationNameAsync()
    {
        return Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            var app = Application.Current;
            return app?.GetType().Name;
        }).Task ?? Task.FromResult<string?>(null);
    }

    protected override Task<List<Microsoft.Maui.DevFlow.Agent.Core.ElementInfo>> BuildTreeAsync()
    {
        return Application.Current?.Dispatcher.InvokeAsync(() => _treeWalker.WalkTree()).Task
               ?? Task.FromResult(new List<Microsoft.Maui.DevFlow.Agent.Core.ElementInfo>());
    }

    protected override Task<T> DispatchOnUIThreadAsync<T>(Func<T> callback)
    {
        return DispatchToApplicationAsync(callback);
    }

    protected override Task<IReadOnlyList<object>> GetInvokeActionTargetsAsync()
    {
        return Application.Current?.Dispatcher.InvokeAsync<IReadOnlyList<object>>(() =>
        {
            var targets = new List<object>();
            if (Application.Current != null)
            {
                targets.Add(Application.Current);
                foreach (Window window in Application.Current.Windows)
                {
                    targets.Add(window);
                }
            }

            return targets;
        }).Task ?? Task.FromResult<IReadOnlyList<object>>(Array.Empty<object>());
    }

    protected override Task<Microsoft.Maui.DevFlow.Agent.Core.ElementInfo?> FindElementAsync(string id)
    {
        return Application.Current?.Dispatcher.InvokeAsync(() => _treeWalker.FindElementById(id)).Task
               ?? Task.FromResult<Microsoft.Maui.DevFlow.Agent.Core.ElementInfo?>(null);
    }

    protected override Task<List<ElementInfo>> QueryElementsAsync(string? type = null, string? automationId = null, string? text = null, int maxResults = 50, int maxDepth = 24)
    {
        return Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            var roots = _treeWalker.WalkTree();
            var all = new List<ElementInfo>();
            foreach (var root in roots)
                Flatten(root, all);

            return all.Where(e =>
                    (string.IsNullOrWhiteSpace(type) || string.Equals(e.Type, type, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrWhiteSpace(automationId) || string.Equals(e.AutomationId, automationId, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrWhiteSpace(text) || ((e.Text?.Contains(text, StringComparison.OrdinalIgnoreCase) == true))))
                .Take(maxResults)
                .ToList();
        }).Task ?? Task.FromResult(new List<ElementInfo>());
    }

    protected override Task<byte[]?> CaptureScreenshotAsync(string? elementId = null, string? selector = null)
    {
        return Application.Current?.Dispatcher.InvokeAsync(() => CaptureScreenshotOnUiThread(elementId, selector)).Task
               ?? Task.FromResult<byte[]?>(null);
    }

    protected override Task<object?> GetWebViewContextsAsync()
    {
        return Application.Current?.Dispatcher.InvokeAsync<object?>(GetWebViewContextsOnUiThread).Task
               ?? Task.FromResult<object?>(new { contexts = Array.Empty<object>() });
    }

    protected override Task<byte[]?> CaptureWebViewScreenshotAsync(string? contextId = null)
    {
        return Application.Current?.Dispatcher.InvokeAsync(() => CaptureWebViewScreenshotOnUiThread(contextId)).Task
               ?? Task.FromResult<byte[]?>(null);
    }

    protected override Task<object?> SendWebViewCdpCommandAsync(string? contextId, string method, JsonElement? @params)
    {
        return Application.Current?.Dispatcher.InvokeAsync<object?>(() => SendWebViewCdpCommandOnUiThread(contextId, method, @params)).Task
               ?? Task.FromResult<object?>(null);
    }

    protected override Task<bool> TryTapAsync(string elementId)
    {
        return Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            var element = _treeWalker.FindElementById(elementId);
            if (element == null) return false;

            var target = _treeWalker.ResolveElementByStableId(element.Id);
            if (target is null) return false;

            return TryInvokeOnElement(target);
        }).Task ?? Task.FromResult(false);
    }

    /// <summary>
    /// Whether synthetic input aimed inside this window can reach it; see the WinForms agent for why.
    /// </summary>
    private static bool CanWindowReceiveNativeInput(Window? window)
        => window is { IsLoaded: true } && WindowsNativeInput.IsForegroundWindow(
            new System.Windows.Interop.WindowInteropHelper(window).Handle);

    protected override async Task<object?> TryTapResponseAsync(string elementId)
    {
        // A native click on a modal LibreWPF button can be acknowledged by macOS before WPF
        // receives it. Toggle controls and ButtonBase have precise semantic equivalents, so use
        // them rather than reporting a successful but ineffective native click.
        var semanticDispatcher = Application.Current?.Dispatcher;
        if (semanticDispatcher is not null)
        {
            var toggleResult = await InvokeUntilNestedLoopAsync<object?>(semanticDispatcher, startedLoop =>
            {
                var target = ResolveElementObject(elementId);
                if (target is not (ToggleButton or ButtonBase))
                    return null;

                var success = CreateSuccessResult(SimulationModes.Semantic, elementId);
                startedLoop(success);
                return TryInvokeOnElement(target) ? success : null;
            }).ConfigureAwait(false);
            if (toggleResult is not null)
                return toggleResult;
        }

#if LIBREWPF
        // macOS has no in-process native tap (WindowsNativeActions is Windows-only and
        // MacOSNativeInput is disabled), so a tap there was always the semantic fallback: a raised
        // Click event that toggles no CheckBox, runs no Command and "clicks" disabled buttons.
        // Click the element's centre for real instead. Only the point is resolved on the UI thread;
        // the click runs off it, because the app has to keep pumping to receive the native events
        // the click produces. This is inside LIBREWPF because only that build runs on macOS: the
        // plain WPF package targets Windows, where the branch is dead code, and the portable
        // in-process pointer helpers live in the LIBREWPF-only region below.
        // A phone or a browser has only the in-process pointer.
        if (PreferInProcessPointer || (OperatingSystem.IsMacOS() && CliclickInput.IsAvailable))
        {
            var point = await DispatchToApplicationAsync<WindowsScreenPoint?>(() =>
                ResolveElementObject(elementId) is FrameworkElement fe ? TryGetScreenPoint(fe) : null).ConfigureAwait(false);
            if (point is WindowsScreenPoint p
                && (PreferInProcessPointer
                    ? await TryPortableWpfMouseClickAsync(p.X, p.Y, 1).ConfigureAwait(false)
                    : await Task.Run(() => CliclickInput.TryClick(p.X, p.Y, 1)).ConfigureAwait(false)))
            {
                return CreateSuccessResult(SimulationModes.Native, elementId);
            }
        }
#endif

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return null;

        return await dispatcher.InvokeAsync<object?>(() =>
        {
            var target = ResolveElementObject(elementId);
            if (target is null)
                return null;

            return ActionSimulationExecutor.Execute(
                () => target is FrameworkElement fe && WindowsNativeActions.TryTap(fe, TryGetScreenPoint, fe => CanWindowReceiveNativeInput(Window.GetWindow(fe))) ? CreateSuccessResult(SimulationModes.Native, elementId) : null,
                () => TryInvokeOnElement(target) ? CreateSuccessResult(SimulationModes.Semantic, elementId) : null);
        }).Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the callback on the UI thread and answers with its result, or earlier: a click whose handler shows a modal dialog
    /// returns only when the dialog closes, which may take another request. The callback hands over the answer for that case
    /// just before it clicks, and a message loop the click starts then delivers it.
    /// </summary>
    private Task<T> InvokeUntilNestedLoopAsync<T>(System.Windows.Threading.Dispatcher dispatcher, Func<Action<T>, T> callback)
    {
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = dispatcher.InvokeAsync(() =>
        {
            try
            {
                answer.TrySetResult(callback(early => dispatcher.BeginInvoke(() => answer.TrySetResult(early))));
            }
            catch (Exception e)
            {
                answer.TrySetException(e);
            }
        });
        operation.Aborted += (_, _) => answer.TrySetCanceled();
        if (operation.Status == System.Windows.Threading.DispatcherOperationStatus.Aborted)
            answer.TrySetCanceled(); // the dispatcher has shut down
        TryWakeProGpuHost(_cachedMainWindow);
        return answer.Task;
    }

    protected override Task<LiveProperty?> ReadLivePropertyAsync(string elementId, string propertyName)
    {
        return Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            var target = ResolveElementObject(elementId);
            var property = target?.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(p => p.CanRead && p.GetIndexParameters().Length == 0
                    && string.Equals(p.Name, propertyName, StringComparison.OrdinalIgnoreCase));
            if (property == null)
                return null;

            try
            {
                return new LiveProperty(Convert.ToString(property.GetValue(target), System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (TargetInvocationException e)
            {
                return new LiveProperty($"<{e.InnerException?.GetType().Name}: {e.InnerException?.Message}>");
            }
        }).Task ?? Task.FromResult<LiveProperty?>(null);
    }

    protected override Task<bool> TryScrollAsync(string elementId, double deltaX, double deltaY)
    {
        return Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            var target = ResolveElementObject(elementId);
            if (target is null) return false;

            var scrollViewer = FindScrollViewer(target);
            if (scrollViewer == null)
                return false;

            if (deltaX != 0)
                scrollViewer.ScrollToHorizontalOffset(Math.Max(0, scrollViewer.HorizontalOffset + deltaX));

            if (deltaY != 0)
                scrollViewer.ScrollToVerticalOffset(Math.Max(0, scrollViewer.VerticalOffset + deltaY));

            return true;
        }).Task ?? Task.FromResult(false);
    }

    protected override Task<bool> TryFillAsync(string elementId, string text)
    {
        return Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            var element = _treeWalker.FindElementById(elementId);
            if (element == null) return false;

            var target = _treeWalker.ResolveElementByStableId(element.Id);
            return target switch
            {
                TextBox textBox => SetText(textBox, text),
                PasswordBox passwordBox => SetPassword(passwordBox, text),
                _ => false
            };
        }).Task ?? Task.FromResult(false);
    }

    protected override Task<object?> TryFillResponseAsync(string elementId, string text)
    {
        return AfterNativeInputAsync(Application.Current?.Dispatcher.InvokeAsync<object?>(() =>
        {
            var target = ResolveElementObject(elementId);
            if (target is null)
                return null;

            return ActionSimulationExecutor.Execute(
                () => target is FrameworkElement fe && WindowsNativeActions.TryTextInput(fe, TryGetScreenPoint, text, replace: true, fe => CanWindowReceiveNativeInput(Window.GetWindow(fe))) ? CreateSuccessResult(SimulationModes.Native, elementId, text: text) : null,
                () =>
                {
                    var success = target switch
                    {
                        TextBox textBox => SetText(textBox, text),
                        PasswordBox passwordBox => SetPassword(passwordBox, text),
                        _ => false
                    };

                    return success ? CreateSuccessResult(SimulationModes.PropertyMutation, elementId, text: text) : null;
                });
        }).Task ?? Task.FromResult<object?>(null));
    }

    /// <summary>
    /// Native keys are only queued when the action returns. The answer waits until the application has handled them, so
    /// that a request that follows sees their effect.
    /// </summary>
    private static async Task<object?> AfterNativeInputAsync(Task<object?> action)
    {
        var result = await action.ConfigureAwait(false);
        if (result is ActionSimulationResult { SimulationMode: SimulationModes.Native } && Application.Current?.Dispatcher is { } dispatcher)
        {
            var idle = dispatcher.InvokeAsync(static () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle).Task;
            await Task.WhenAny(idle, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
        }

        return result;
    }

    protected override Task<bool> TryClearAsync(string elementId)
        => TryFillAsync(elementId, string.Empty);

    protected override Task<object?> TryClearResponseAsync(string elementId)
        => TryFillResponseAsync(elementId, string.Empty);

    protected override Task<bool> TryFocusAsync(string elementId)
    {
        return Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            var element = _treeWalker.FindElementById(elementId);
            if (element == null) return false;
            var target = _treeWalker.ResolveElementByStableId(element.Id);
            return target switch
            {
                UIElement ui => ui.Focus(),
                ContentElement ce => ce.Focus(),
                _ => false
            };
        }).Task ?? Task.FromResult(false);
    }

    protected override Task<object?> TryFocusResponseAsync(string elementId)
    {
        return Application.Current?.Dispatcher.InvokeAsync<object?>(() =>
        {
            var target = ResolveElementObject(elementId);
            if (target is null)
                return null;

            return ActionSimulationExecutor.Execute(
                () => target is FrameworkElement fe && WindowsNativeActions.TryTap(fe, TryGetScreenPoint, fe => CanWindowReceiveNativeInput(Window.GetWindow(fe))) ? CreateSuccessResult(SimulationModes.Native, elementId) : null,
                () =>
                {
                    var success = target switch
                    {
                        UIElement ui => ui.Focus(),
                        ContentElement ce => ce.Focus(),
                        _ => false
                    };

                    return success ? CreateSuccessResult(SimulationModes.Semantic, elementId) : null;
                });
        }).Task ?? Task.FromResult<object?>(null);
    }

    protected override Task<object?> TryKeyAsync(string? elementId, string? key, string? text)
    {
        return AfterNativeInputAsync(Application.Current?.Dispatcher.InvokeAsync<object?>(() =>
        {
            var keyValue = key ?? text ?? string.Empty;
            var normalized = keyValue.Trim().ToLowerInvariant();
            var insertText = text ?? (keyValue.Length == 1 ? keyValue : null);

            if (string.IsNullOrWhiteSpace(elementId))
                return CreateSuccessResult(SimulationModes.Semantic, elementId, key: keyValue, text: text);

            var target = ResolveElementObject(elementId);
            if (target == null)
                return null;

            if (target is FrameworkElement fe && WindowsNativeActions.TryKeyInput(fe, TryGetScreenPoint, normalized, insertText, fe => CanWindowReceiveNativeInput(Window.GetWindow(fe))))
                return CreateSuccessResult(SimulationModes.Native, elementId, key: keyValue, text: text);

            var ok = target switch
            {
                TextBox tb => ApplyTextBoxKey(tb, normalized, insertText),
                PasswordBox pb => ApplyPasswordBoxKey(pb, normalized, insertText),
                _ => false
            };

            return ok ? CreateSuccessResult(SimulationModes.PropertyMutation, elementId, key: keyValue, text: text) : null;
        }).Task ?? Task.FromResult<object?>(null));
    }

    protected override Task<bool> TryBackAsync()
    {
        return Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            var app = Application.Current;
            if (app == null)
                return false;

            var active = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
            if (active != null && active != app.MainWindow)
            {
                active.Close();
                return true;
            }

            return false;
        }).Task ?? Task.FromResult(false);
    }

    protected override async Task<object?> TryBackResponseAsync()
        => await TryBackAsync().ConfigureAwait(false) ? CreateSuccessResult(SimulationModes.Semantic) : null;

    protected override async Task<object?> TryDragResponseAsync(DragRequest request)
    {
        var resolved = await DispatchToApplicationAsync<ResolvedDrag?>(() =>
        {
            if (request.Global && request.FromX.HasValue && request.FromY.HasValue)
            {
                double toX = request.ToX ?? (request.FromX.Value + (request.Dx ?? 0));
                double toY = request.ToY ?? (request.FromY.Value + (request.Dy ?? 0));
                var steps = request.Steps is > 0 ? request.Steps.Value : 24;
                return new ResolvedDrag(request.FromX.Value, request.FromY.Value, toX, toY, steps, "native-global", null);
            }

            if (!TryResolveScreenPoint(request.FromId, request.FromX, request.FromY, out var fromX, out var fromY))
                return new ResolvedDrag(0, 0, 0, 0, 0, "native", "could not resolve source point (need fromId or fromX/fromY)");

            double targetX, targetY;
            if (TryResolveScreenPoint(request.ToId, request.ToX, request.ToY, out var tx, out var ty))
            {
                targetX = tx; targetY = ty;
            }
            else if (request.Dx.HasValue || request.Dy.HasValue)
            {
                targetX = fromX + (request.Dx ?? 0);
                targetY = fromY + (request.Dy ?? 0);
            }
            else
            {
                return new ResolvedDrag(0, 0, 0, 0, 0, "native", "could not resolve target point (need toId, toX/toY, or dx/dy)");
            }

            var stepCount = request.Steps is > 0 ? request.Steps.Value : 24;
            return new ResolvedDrag(fromX, fromY, targetX, targetY, stepCount, "native", null);
        }).ConfigureAwait(false);

        if (resolved == null)
            return new { ok = false, reason = "no Application" };
        if (resolved.Error != null)
            return new { ok = false, reason = resolved.Error };

        if (CliclickInput.IsAvailable && !PreferInProcessPointer)
        {
            var clickDragOk = await Task.Run(() =>
                CliclickInput.TryDrag(resolved.FromX, resolved.FromY, resolved.ToX, resolved.ToY, resolved.Steps)).ConfigureAwait(false);
            if (clickDragOk)
            {
                return new
                {
                    ok = true,
                    mode = "cliclick",
                    from = new { x = resolved.FromX, y = resolved.FromY },
                    to = new { x = resolved.ToX, y = resolved.ToY },
                    steps = resolved.Steps
                };
            }
        }

        if (PreferInProcessPointer || (OperatingSystem.IsMacOS() && !request.Global))
        {
            var portableSuccess = await TryPortableWpfMouseDragAsync(resolved.FromX, resolved.FromY, resolved.ToX, resolved.ToY, resolved.Steps).ConfigureAwait(false);
            if (portableSuccess)
            {
                return new
                {
                    ok = true,
                    mode = "portable-wpf",
                    from = new { x = resolved.FromX, y = resolved.FromY },
                    to = new { x = resolved.ToX, y = resolved.ToY },
                    steps = resolved.Steps
                };
            }
        }

        var success = await Task.Run(() => TryNativeMouseDrag(resolved.FromX, resolved.FromY, resolved.ToX, resolved.ToY, resolved.Steps)).ConfigureAwait(false);
        return new
        {
            ok = success,
            mode = resolved.Mode,
            from = new { x = resolved.FromX, y = resolved.FromY },
            to = new { x = resolved.ToX, y = resolved.ToY },
            steps = resolved.Steps,
            note = BuildNativeMouseNote(success)
        };
    }

    protected override async Task<object?> TryClickResponseAsync(ClickRequest request)
    {
        var resolved = await DispatchToApplicationAsync<ResolvedClick?>(() =>
        {
            double x, y;
            if (request.Global)
            {
                x = request.X!.Value;
                y = request.Y!.Value;
            }
            else if (TryResolveScreenPoint(null, request.X, request.Y, out var sx, out var sy))
            {
                x = sx; y = sy;
            }
            else
            {
                return new ResolvedClick(0, 0, request.Global ? "native-global" : "native", request.ClickCount, "could not resolve click coordinates");
            }

            return new ResolvedClick(x, y, request.Global ? "native-global" : "native", request.ClickCount, null);
        }).ConfigureAwait(false);

        if (resolved == null)
            return new { ok = false, reason = "no Application" };
        if (resolved.Error != null)
            return new { ok = false, reason = resolved.Error };

        if (PreferInProcessPointer)
        {
            var inProcessOk = await TryPortableWpfMouseClickAsync(resolved.X, resolved.Y, resolved.ClickCount).ConfigureAwait(false);
            return new { ok = inProcessOk, mode = "portable-wpf", x = resolved.X, y = resolved.Y };
        }

        if (CliclickInput.IsAvailable)
        {
            var clickOk = await Task.Run(() => CliclickInput.TryClick(resolved.X, resolved.Y, resolved.ClickCount)).ConfigureAwait(false);
            if (clickOk)
                return new { ok = true, mode = "cliclick", x = resolved.X, y = resolved.Y };
        }

        var ok = await Task.Run(() => TryNativeMouseClick(resolved.X, resolved.Y, resolved.ClickCount)).ConfigureAwait(false);
        return new { ok, mode = resolved.Mode, x = resolved.X, y = resolved.Y, note = BuildNativeMouseNote(ok) };
    }

    protected override async Task<object?> TryPressResponseAsync(ClickRequest request)
    {
        var x = request.X!.Value;
        var y = request.Y!.Value;
        if (!CliclickInput.TryParseButton(request.Button, out var button))
            return new { ok = false, reason = $"Unknown button '{request.Button}'; use left, right or middle" };

        // XTest keeps the button state across separate calls, which is what decomposed
        // press/drag-move/release needs in order to hold a drag open between requests.
        if (OperatingSystem.IsLinux() && LinuxNativeInput.IsAvailable)
        {
            if (button != CliclickInput.MouseButton.Left)
                return new { ok = false, reason = "only the left button is supported on Linux (XTest)" };

            var linuxOk = await LinuxPressDownAsync(x, y).ConfigureAwait(false);
            return new { ok = linuxOk, mode = "xtest", x, y, button = "left" };
        }

        if (OperatingSystem.IsWindows())
        {
            if (button == CliclickInput.MouseButton.Middle)
                return new { ok = false, reason = "only the left and right buttons are supported on Windows" };

            var windowsOk = await Task.Run(() => WindowsNativeInput.TryMousePress(
                (int)Math.Round(x), (int)Math.Round(y), button == CliclickInput.MouseButton.Left)).ConfigureAwait(false);
            return new { ok = windowsOk, mode = "sendinput", x, y, button = button.ToString().ToLowerInvariant() };
        }

        if (PreferInProcessPointer)
        {
            if (button != CliclickInput.MouseButton.Left)
                return new { ok = false, reason = "only the left button is supported by in-process pointer input" };
            var inProcessOk = await TryPortableWpfMouseStepAsync(4, x, y).ConfigureAwait(false);
            return new { ok = inProcessOk, mode = "portable-wpf", x, y, button = "left" };
        }

        if (!CliclickInput.IsAvailable)
            return new { ok = false, reason = "decomposed press/drag-move/release needs the CliclickSharp shipped beside the application on macOS, or an X display (X11/XWayland) on Linux" };

        var ok = await Task.Run(() => CliclickInput.TryPressDown(x, y, button)).ConfigureAwait(false);
        return new { ok, mode = "cliclick", x, y, button = button.ToString().ToLowerInvariant() };
    }

    protected override async Task<object?> TryDragMoveResponseAsync(ClickRequest request)
    {
        var x = request.X!.Value;
        var y = request.Y!.Value;
        if (!CliclickInput.TryParseButton(request.Button, out var button))
            return new { ok = false, reason = $"Unknown button '{request.Button}'; use left, right or middle" };

        // XTest keeps the button state across separate calls, which is what decomposed
        // press/drag-move/release needs in order to hold a drag open between requests.
        if (OperatingSystem.IsLinux() && LinuxNativeInput.IsAvailable)
        {
            if (button != CliclickInput.MouseButton.Left)
                return new { ok = false, reason = "only the left button is supported on Linux (XTest)" };

            var linuxOk = await LinuxMoveAsync(x, y).ConfigureAwait(false);
            return new { ok = linuxOk, mode = "xtest", x, y, button = "left" };
        }

        if (OperatingSystem.IsWindows())
        {
            if (button == CliclickInput.MouseButton.Middle)
                return new { ok = false, reason = "only the left and right buttons are supported on Windows" };

            var windowsOk = await Task.Run(() => WindowsNativeInput.TryMouseDragMove(
                (int)Math.Round(x), (int)Math.Round(y))).ConfigureAwait(false);
            return new { ok = windowsOk, mode = "sendinput", x, y, button = button.ToString().ToLowerInvariant() };
        }

        if (PreferInProcessPointer)
        {
            if (button != CliclickInput.MouseButton.Left)
                return new { ok = false, reason = "only the left button is supported by in-process pointer input" };
            var inProcessOk = await TryPortableWpfMouseStepAsync(3, x, y).ConfigureAwait(false);
            return new { ok = inProcessOk, mode = "portable-wpf", x, y, button = "left" };
        }

        if (!CliclickInput.IsAvailable)
            return new { ok = false, reason = "decomposed press/drag-move/release needs the CliclickSharp shipped beside the application on macOS, or an X display (X11/XWayland) on Linux" };

        var ok = await Task.Run(() => CliclickInput.TryDragMoveTo(x, y, button)).ConfigureAwait(false);
        return new { ok, mode = "cliclick", x, y, button = button.ToString().ToLowerInvariant() };
    }

    protected override async Task<object?> TryReleaseResponseAsync(ClickRequest request)
    {
        var x = request.X!.Value;
        var y = request.Y!.Value;
        if (!CliclickInput.TryParseButton(request.Button, out var button))
            return new { ok = false, reason = $"Unknown button '{request.Button}'; use left, right or middle" };

        // XTest keeps the button state across separate calls, which is what decomposed
        // press/drag-move/release needs in order to hold a drag open between requests.
        if (OperatingSystem.IsLinux() && LinuxNativeInput.IsAvailable)
        {
            if (button != CliclickInput.MouseButton.Left)
                return new { ok = false, reason = "only the left button is supported on Linux (XTest)" };

            var linuxOk = await LinuxReleaseAsync(x, y).ConfigureAwait(false);
            return new { ok = linuxOk, mode = "xtest", x, y, button = "left" };
        }

        if (OperatingSystem.IsWindows())
        {
            if (button == CliclickInput.MouseButton.Middle)
                return new { ok = false, reason = "only the left and right buttons are supported on Windows" };

            var windowsOk = await Task.Run(() => WindowsNativeInput.TryMouseRelease(
                (int)Math.Round(x), (int)Math.Round(y), button == CliclickInput.MouseButton.Left)).ConfigureAwait(false);
            return new { ok = windowsOk, mode = "sendinput", x, y, button = button.ToString().ToLowerInvariant() };
        }

        if (PreferInProcessPointer)
        {
            if (button != CliclickInput.MouseButton.Left)
                return new { ok = false, reason = "only the left button is supported by in-process pointer input" };
            var inProcessOk = await TryPortableWpfMouseStepAsync(5, x, y).ConfigureAwait(false);
            return new { ok = inProcessOk, mode = "portable-wpf", x, y, button = "left" };
        }

        if (!CliclickInput.IsAvailable)
            return new { ok = false, reason = "decomposed press/drag-move/release needs the CliclickSharp shipped beside the application on macOS, or an X display (X11/XWayland) on Linux" };

        var ok = await Task.Run(() => CliclickInput.TryRelease(x, y, button)).ConfigureAwait(false);
        return new { ok, mode = "cliclick", x, y, button = button.ToString().ToLowerInvariant() };
    }

    protected override async Task<object?> TryKeyDownResponseAsync(string key)
    {
        if (!CliclickInput.IsAvailable)
            return new { ok = false, reason = "keydown/keyup needs the CliclickSharp shipped beside the application on macOS - not implemented for other platforms yet" };

        var ok = await Task.Run(() => CliclickInput.TryKeyDown(key)).ConfigureAwait(false);
        return new { ok, mode = "cliclick", key };
    }

    protected override async Task<object?> TryKeyUpResponseAsync(string key)
    {
        if (!CliclickInput.IsAvailable)
            return new { ok = false, reason = "keydown/keyup needs the CliclickSharp shipped beside the application on macOS - not implemented for other platforms yet" };

        var ok = await Task.Run(() => CliclickInput.TryKeyUp(key)).ConfigureAwait(false);
        return new { ok, mode = "cliclick", key };
    }

    // Input sources must be read and selected on the application dispatcher: TISSelectInputSource
    // blocks when called from an HTTP worker thread (the window server switches the source through
    // the main run loop), and the agent request would time out.
    protected override async Task<object?> TryInputSourceResponseAsync()
    {
        if (!MacOSInputSource.IsAvailable)
            return null;
        var current = await DispatchToApplicationAsync(() => MacOSInputSource.Current()).ConfigureAwait(false);
        return new { ok = true, current };
    }

    protected override async Task<object?> TrySelectInputSourceResponseAsync(string id)
    {
        if (!MacOSInputSource.IsAvailable)
            return null;
        var selected = await DispatchToApplicationAsync(() => MacOSInputSource.Select(id)).ConfigureAwait(false);
        var current = await DispatchToApplicationAsync(() => MacOSInputSource.Current()).ConfigureAwait(false);
        return new {
            ok = selected,
            current,
            error = selected ? null : "The input source '" + id + "' is not enabled or could not be selected."
        };
    }

    protected override async Task<object?> TryMoveResponseAsync(MoveRequest request)
    {
        if (CliclickInput.IsAvailable)
        {
            var resolvedMove = await DispatchToApplicationAsync<(bool Ok, double X, double Y)>(() =>
            {
                var ok = TryResolveScreenPoint(request.ElementId, request.X, request.Y, out var x, out var y);
                return (ok, x, y);
            }).ConfigureAwait(false);

            if (resolvedMove.Ok)
            {
                var moveOk = await Task.Run(() => CliclickInput.TryMove(resolvedMove.X, resolvedMove.Y)).ConfigureAwait(false);
                if (moveOk)
                    return new { ok = true, mode = "cliclick", x = resolvedMove.X, y = resolvedMove.Y };
            }
        }

        if (!string.IsNullOrWhiteSpace(request.ElementId))
        {
            var portable = await DispatchToApplicationAsync(() =>
            {
                var target = ResolveElementObject(request.ElementId) as FrameworkElement;
                if (target == null)
                    return false;
                target.UpdateLayout();
                return target.IsVisible && target.ActualWidth > 0 && target.ActualHeight > 0 &&
                    TryProcessPortableWpfMouseMove(target);
            }).ConfigureAwait(false);
            if (portable)
                return new { ok = true, mode = "portable", elementId = request.ElementId };
        }

        var resolved = await DispatchToApplicationAsync<(bool Ok, double X, double Y)>(() =>
        {
            var ok = TryResolveScreenPoint(request.ElementId, request.X, request.Y, out var x, out var y);
            return (ok, x, y);
        }).ConfigureAwait(false);

        if (!resolved.Ok)
            return null;

        var ok = await Task.Run(() => TryNativeMouseMove(resolved.X, resolved.Y)).ConfigureAwait(false);
        return new { ok, mode = "native", x = resolved.X, y = resolved.Y, note = BuildNativeMouseNote(ok) };
    }

    private static bool TryProcessPortableWpfMouseMove(FrameworkElement element)
    {
        try
        {
            var source = PresentationSource.FromVisual(element);
            if (source?.RootVisual is not Visual root)
                return false;

            var center = new Point(element.ActualWidth / 2d, element.ActualHeight / 2d);
            var rootPoint = element.TransformToAncestor(root).Transform(center);
            var assembly = typeof(Window).Assembly;
            var serviceType = assembly.GetType("System.Windows.PortableWindowActivationService");
            var inputType = assembly.GetType("System.Windows.PortableInputEventArgs");
            var kindType = assembly.GetType("System.Windows.PortableInputEventKind");
            var buttonType = assembly.GetType("System.Windows.PortableMouseButton");
            var modifiersType = assembly.GetType("System.Windows.PortableInputModifiers");
            var processInput = serviceType?.GetMethod(
                "ProcessInputForSource", BindingFlags.NonPublic | BindingFlags.Static);
            var ctor = inputType?.GetConstructor(
                BindingFlags.NonPublic | BindingFlags.Instance,
                binder: null,
                types: [kindType!, typeof(string), typeof(int), typeof(char?), typeof(double),
                    typeof(double), typeof(double), typeof(double), buttonType!, modifiersType!],
                modifiers: null);
            if (processInput == null || ctor == null || kindType == null || buttonType == null || modifiersType == null)
                return false;

            var input = ctor.Invoke([
                Enum.ToObject(kindType, 3), null, 0, null, rootPoint.X, rootPoint.Y,
                0d, 0d, Enum.ToObject(buttonType, 0), Enum.ToObject(modifiersType, 0)]);
            processInput.Invoke(null, [source, input]);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed record ResolvedDrag(double FromX, double FromY, double ToX, double ToY, int Steps, string Mode, string? Error);
    private sealed record ResolvedClick(double X, double Y, string Mode, int ClickCount, string? Error);

    /// <summary>
    /// Opt-in in-process pointer input on macOS: DEVFLOW_POINTER_MODE=in-process routes tap, click,
    /// drag and press/drag-move/release through the portable WPF input pipeline instead of
    /// CliclickSharp/cliclick. Those post OS-level CGEvents, which macOS silently discards unless the
    /// process is trusted for Accessibility - the helper still exits successfully, so a test sees
    /// "ok" while nothing happened. In-process input needs no trust and does not move the real cursor.
    /// A phone or a browser lets no application post input to the system, so there it is the only way.
    /// </summary>
    internal static bool PreferInProcessPointer => IsSingleSurface
        || OperatingSystem.IsMacOS()
        && string.Equals(Environment.GetEnvironmentVariable("DEVFLOW_POINTER_MODE"), "in-process", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the application draws all its windows, one over the other, on one surface: phones and browsers.</summary>
    private static bool IsSingleSurface => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsBrowser();

    private async Task<bool> TryPortableWpfMouseClickAsync(double x, double y, int clickCount)
    {
        var window = await ResolvePortableWpfInputWindowAsync(x, y).ConfigureAwait(false);
        if (window == null)
            return false;
        if (!await TryProcessPortableWpfMouseInputAsync(window, 3, x, y, 0).ConfigureAwait(false))
            return false;
        for (var i = 0; i < Math.Max(1, clickCount); i++)
        {
            await Task.Delay(16).ConfigureAwait(false);
            if (!await TryProcessPortableWpfMouseInputAsync(window, 4, x, y, 1).ConfigureAwait(false))
                return false;
            await Task.Delay(16).ConfigureAwait(false);
            if (!await TryProcessPortableWpfMouseInputAsync(window, 5, x, y, 1).ConfigureAwait(false))
                return false;
        }
        return true;
    }

    /// <summary>One step of a decomposed in-process gesture: 3 move, 4 down, 5 up (left button).</summary>
    private async Task<bool> TryPortableWpfMouseStepAsync(int kind, double x, double y)
    {
        var window = await ResolvePortableWpfInputWindowAsync(x, y).ConfigureAwait(false);
        return window != null && await TryProcessPortableWpfMouseInputAsync(window, kind, x, y, kind == 3 ? 0 : 1).ConfigureAwait(false);
    }

    private async Task<bool> TryPortableWpfMouseDragAsync(double fromX, double fromY, double toX, double toY, int steps)
    {
        if (steps < 1)
            steps = 1;

        var dragWindow = await ResolvePortableWpfInputWindowAsync(fromX, fromY).ConfigureAwait(false);
        if (dragWindow == null)
            return false;

        if (!await TryProcessPortableWpfMouseInputAsync(dragWindow, 3, fromX, fromY, 0).ConfigureAwait(false))
            return false;
        await Task.Delay(16).ConfigureAwait(false);

        if (!await TryProcessPortableWpfMouseInputAsync(dragWindow, 4, fromX, fromY, 1).ConfigureAwait(false))
            return false;
        await Task.Delay(200).ConfigureAwait(false);

        for (var i = 1; i <= steps; i++)
        {
            var t = (double)i / steps;
            var x = fromX + (toX - fromX) * t;
            var y = fromY + (toY - fromY) * t;
            if (!await TryProcessPortableWpfMouseInputAsync(dragWindow, 3, x, y, 0).ConfigureAwait(false))
                return false;
            await Task.Delay(16).ConfigureAwait(false);
        }

        return await TryProcessPortableWpfMouseInputAsync(dragWindow, 5, toX, toY, 1).ConfigureAwait(false);
    }

    private Task<Window?> ResolvePortableWpfInputWindowAsync(double screenX, double screenY)
    {
        return DispatchToApplicationAsync(() =>
        {
            var app = Application.Current;
            if (app == null)
                return null;

            foreach (Window window in app.Windows.OfType<Window>().Reverse())
            {
                if (!window.IsVisible)
                    continue;

                var point = window.PointFromScreen(new System.Windows.Point(screenX, screenY));
                if (point.X >= 0 && point.Y >= 0 && point.X <= window.ActualWidth && point.Y <= window.ActualHeight)
                    return window;
            }

            return app.MainWindow ?? app.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible);
        });
    }

    private Task<bool> TryProcessPortableWpfMouseInputAsync(Window window, int kind, double screenX, double screenY, int button)
    {
        if (Application.Current?.Dispatcher is not { } dispatcher)
            return Task.FromResult(false);

        return InvokeUntilNestedLoopAsync(dispatcher, (Action<bool> startedLoop) =>
        {
            if (!window.IsVisible)
                return false;

            var rootPoint = window.PointFromScreen(new System.Windows.Point(screenX, screenY));
            startedLoop(true);
            return TryProcessPortableWpfMouseInput(window, kind, rootPoint.X, rootPoint.Y, button);
        });
    }

    private static bool TryProcessPortableWpfMouseInput(Window window, int kind, double x, double y, int button)
    {
        try
        {
            var serviceType = typeof(Window).Assembly.GetType("System.Windows.PortableWindowActivationService");
            var inputType = typeof(Window).Assembly.GetType("System.Windows.PortableInputEventArgs");
            var kindType = typeof(Window).Assembly.GetType("System.Windows.PortableInputEventKind");
            var buttonType = typeof(Window).Assembly.GetType("System.Windows.PortableMouseButton");
            var modifiersType = typeof(Window).Assembly.GetType("System.Windows.PortableInputModifiers");
            var processInput = serviceType?.GetMethod(
                "ProcessInput",
                BindingFlags.NonPublic | BindingFlags.Static,
                binder: null,
                types: [typeof(Window), inputType!],
                modifiers: null);
            var ctor = inputType?.GetConstructor(
                BindingFlags.NonPublic | BindingFlags.Instance,
                binder: null,
                types:
                [
                    kindType!,
                    typeof(string),
                    typeof(int),
                    typeof(char?),
                    typeof(double),
                    typeof(double),
                    typeof(double),
                    typeof(double),
                    buttonType!,
                    modifiersType!,
                ],
                modifiers: null);
            if (processInput == null || ctor == null || kindType == null || buttonType == null || modifiersType == null)
                return false;

            var input = ctor.Invoke(
            [
                Enum.ToObject(kindType, kind),
                null,
                0,
                null,
                x,
                y,
                0d,
                0d,
                Enum.ToObject(buttonType, button),
                Enum.ToObject(modifiersType, 0),
            ]);

            processInput.Invoke(null, [window, input]);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryNativeMouseDrag(double fromX, double fromY, double toX, double toY, int steps)
    {
        if (OperatingSystem.IsWindows())
            return WindowsNativeInput.TryMouseDrag(fromX, fromY, toX, toY, steps);

        if (OperatingSystem.IsMacOS())
            return MacOSNativeInput.TryMouseDrag(fromX, fromY, toX, toY, steps);

        if (OperatingSystem.IsLinux())
            return LinuxNativeInput.TryMouseDrag(fromX, fromY, toX, toY, steps);

        return false;
    }

    private static bool TryNativeMouseClick(double x, double y, int clickCount)
    {
        if (OperatingSystem.IsWindows())
            return WindowsNativeInput.TryMouseClick((int)Math.Round(x), (int)Math.Round(y), clickCount);

        if (OperatingSystem.IsMacOS())
            return MacOSNativeInput.TryMouseClick(x, y, clickCount);

        if (OperatingSystem.IsLinux())
            return LinuxNativeInput.TryMouseClick(x, y, clickCount);

        return false;
    }

    private static bool TryNativeMouseMove(double x, double y)
    {
        if (OperatingSystem.IsWindows())
            return WindowsNativeInput.TryMouseDragMove((int)Math.Round(x), (int)Math.Round(y));

        if (OperatingSystem.IsMacOS())
            return MacOSNativeInput.TryMouseMove(x, y);

        if (OperatingSystem.IsLinux())
            return LinuxNativeInput.TryMouseMove(x, y);

        return false;
    }

    private static string? BuildNativeMouseNote(bool ok)
    {
        if (ok)
            return null;

        if (OperatingSystem.IsMacOS())
            return "CGEventPost may require Accessibility (TCC) permission for the host process.";

        if (OperatingSystem.IsLinux())
            return "XTest injection needs a reachable X display (X11 or XWayland); it is unavailable on a pure Wayland session.";

        if (!OperatingSystem.IsWindows())
            return "native mouse injection is supported on Windows, macOS and Linux (X11/XWayland) only.";

        return null;
    }

    private bool TryResolveScreenPoint(string? elementId, double? winX, double? winY, out double x, out double y)
    {
        x = 0; y = 0;

        if (winX.HasValue && winY.HasValue && string.IsNullOrWhiteSpace(elementId))
        {
            var window = Application.Current?.MainWindow;
            if (window == null) return false;
            var screenPt = window.PointToScreen(new System.Windows.Point(winX.Value, winY.Value));
            x = screenPt.X; y = screenPt.Y;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(elementId))
        {
            var element = _treeWalker.FindElementById(elementId);
            if (element == null) return false;
            var target = _treeWalker.ResolveElementByStableId(element.Id);
            if (target is not System.Windows.FrameworkElement fe) return false;
            if (!fe.IsVisible || fe.ActualWidth <= 0 || fe.ActualHeight <= 0) return false;

            var center = new System.Windows.Point(fe.ActualWidth / 2d, fe.ActualHeight / 2d);
            var screenPt = fe.PointToScreen(center);
            x = screenPt.X; y = screenPt.Y;
            return true;
        }

        return false;
    }

    private Task<T> DispatchToApplicationAsync<T>(Func<T> callback)
    {
        var app = Application.Current;
        if (app == null)
            return Task.FromResult(callback());

        if (app.Dispatcher.CheckAccess())
        {
            CacheMainWindow(app);
            return Task.FromResult(callback());
        }

        var operation = app.Dispatcher.InvokeAsync(callback);
        TryWakeProGpuHost(_cachedMainWindow ?? TryGetMainWindowUnsafe(app));
        return operation.Task;
    }

    private void CacheMainWindow(Application? app)
    {
        if (app == null)
            return;

        try
        {
            _cachedMainWindow = app.MainWindow;
        }
        catch
        {
        }
    }

    private void TryWakeProGpuHost(Window? window)
    {
        if (window == null)
            return;

        try
        {
            var type = Type.GetType("System.Windows.Media.ProGPU.ProGpuWpfDiagnostics, OpenAvalon.Wpf");
            var renderMethod = type?.GetMethod("TryRequestRender", BindingFlags.Public | BindingFlags.Static);
            var wakeMethod = type?.GetMethod("TryWakeNativeLoop", BindingFlags.Public | BindingFlags.Static);
            renderMethod?.Invoke(null, new object?[] { window });
            wakeMethod?.Invoke(null, new object?[] { window });
        }
        catch
        {
        }
    }

    private Window? _cachedMainWindow;

    private static Window? TryGetMainWindowUnsafe(Application app)
    {
        try
        {
            var field = typeof(Application).GetField("_mainWindow", BindingFlags.Instance | BindingFlags.NonPublic);
            return field?.GetValue(app) as Window;
        }
        catch
        {
            return null;
        }
    }

    private DependencyObject? ResolveElementObject(string elementId)
    {
        var element = _treeWalker.FindElementById(elementId);
        return element == null ? null : _treeWalker.ResolveElementByStableId(element.Id);
    }

    private static bool SetText(TextBox textBox, string text)
    {
        textBox.Text = text;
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

    private static bool SetPassword(PasswordBox passwordBox, string text)
    {
        passwordBox.Password = text;
        return true;
    }

    private static bool ApplyTextBoxKey(TextBox textBox, string normalizedKey, string? insertText)
    {
        if (normalizedKey is "enter" or "return")
        {
            textBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(textBox), 0, Key.Enter)
            { RoutedEvent = Keyboard.KeyDownEvent });
            return true;
        }

        if (normalizedKey is "backspace" or "delete")
        {
            if (!string.IsNullOrEmpty(textBox.Text))
                textBox.Text = textBox.Text[..^1];
            return true;
        }

        if (!string.IsNullOrEmpty(insertText))
        {
            textBox.Text += insertText;
            return true;
        }

        return false;
    }

    private static bool ApplyPasswordBoxKey(PasswordBox passwordBox, string normalizedKey, string? insertText)
    {
        if (normalizedKey is "backspace" or "delete")
        {
            if (!string.IsNullOrEmpty(passwordBox.Password))
                passwordBox.Password = passwordBox.Password[..^1];
            return true;
        }

        if (normalizedKey is "enter" or "return")
            return true;

        if (!string.IsNullOrEmpty(insertText))
        {
            passwordBox.Password += insertText;
            return true;
        }

        return false;
    }

    private static WindowsScreenPoint? TryGetScreenPoint(FrameworkElement element)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return null;

        try
        {
            var center = new Point(element.ActualWidth / 2d, element.ActualHeight / 2d);
            var screen = element.PointToScreen(center);
            if (OperatingSystem.IsMacOS()
                && Window.GetWindow(element) is { } window
                && MacOSWindowOrigin.TryGetKeyWindowContentOrigin() is { } nativeOrigin)
            {
                // LibreWPF's portable presentation source can temporarily expose client-relative
                // PointToScreen values.  Calibrate against the key NSWindow's actual content
                // origin; using the delta keeps this correct once the source has an origin too.
                var reportedOrigin = window.PointToScreen(new Point());
                screen = new Point(
                    screen.X + nativeOrigin.X - reportedOrigin.X,
                    screen.Y + nativeOrigin.Y - reportedOrigin.Y);
            }
            return new WindowsScreenPoint((int)Math.Round(screen.X), (int)Math.Round(screen.Y));
        }
        catch
        {
            return null;
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject element)
    {
        if (element is ScrollViewer sv)
            return sv;

        var current = element;
        while (current != null)
        {
            if (current is ScrollViewer found)
                return found;

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private bool TryInvokeOnElement(DependencyObject target)
    {
        try
        {
            if (target is ToggleButton toggleButton)
            {
                toggleButton.IsChecked = toggleButton.IsChecked != true;
                return true;
            }

            if (target is ButtonBase buttonBase)
            {
                // Raising Click alone skips ButtonBase's normal OnClick path on LibreWPF. Invoke
                // that path so IsDefault/Command processing and the control's XAML Click handler
                // observe the same transition as a real button activation.
                typeof(ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(buttonBase, null);
                return true;
            }

            if (target is UIElement ui)
            {
                ui.Focus();
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    private static byte[]? CapturePrimaryWindowScreenshot()
    {
#if LIBREWPF
        if (IsSingleSurface)
            return CaptureSurface();
#endif

        var app = Application.Current;
        var window = app?.MainWindow ?? app?.Windows.OfType<Window>().FirstOrDefault();
        if (window == null)
            return null;

        var width = (int)Math.Ceiling(window.ActualWidth);
        var height = (int)Math.Ceiling(window.ActualHeight);
        if (width <= 0 || height <= 0)
            return null;

#if LIBREWPF
        var progpuPng = TryCaptureViaProGpu(window);
        if (progpuPng != null)
            return progpuPng;

        // What the window server shows, title bar included, rather than the window drawn again.
        if (OperatingSystem.IsMacOS())
            return MacWindowCapture.CapturePng(NativeWindowNumber(window), window.Title);
#endif

        var source = PresentationSource.FromVisual(window);
        var dpi = 96.0;
        if (source?.CompositionTarget != null)
            dpi = 96.0 * source.CompositionTarget.TransformToDevice.M11;

        var rtb = new RenderTargetBitmap((int)Math.Ceiling(width * dpi / 96), (int)Math.Ceiling(height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(window);
        return EncodePng(rtb);
    }

    private static byte[] EncodePng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

#if LIBREWPF
    /// <summary>
    /// What a phone or browser application shows: its active window, which there draws the windows below it itself, with the
    /// open popups. The bars and keyboard of the system and the native web views are not in it.
    /// </summary>
    private static byte[]? CaptureSurface()
    {
        var windows = Application.Current?.Windows.OfType<Window>().Where(w => w.IsVisible).ToList();
        var top = windows?.FirstOrDefault(w => w.IsActive) ?? windows?.LastOrDefault();
        if (top == null || RenderRoot(top) is not { } surface)
            return null;

        // A popup of a window below is hidden while another covers that window.
        var popups = WpfVisualTreeWalker.OpenPopupRoots().OfType<FrameworkElement>()
            .Where(root => LogicalTreeHelper.GetParent(root) is not Popup popup
                || Window.GetWindow(popup.PlacementTarget ?? popup) is not { } owner || owner == top).ToList();
        if (popups.Count > 0)
        {
            // Where a popup is on the surface is in pixels, what is drawn into the bitmap in its units.
            var unit = 96 / surface.DpiX;
            var drawn = new DrawingVisual();
            using (var context = drawn.RenderOpen())
            {
                foreach (var root in popups)
                {
                    if (RenderRoot(root) is not { } image)
                        continue;
                    var origin = root.PointToScreen(new Point());
                    context.DrawImage(image, new Rect(origin.X * unit, origin.Y * unit, image.PixelWidth * unit, image.PixelHeight * unit));
                }
            }
            surface.Render(drawn);
        }
        return EncodePng(surface);
    }

    /// <summary>The element cut out of its window or popup; that alone is drawn, without what lies over it.</summary>
    private static byte[]? CapturePortableElement(FrameworkElement element)
    {
        // A Popup element only marks the place; its content is shown in a window of its own.
        if (element is Popup popup)
        {
            if (!popup.IsOpen || popup.Child is not FrameworkElement child)
                return null;
            element = child;
        }

        if (!element.IsVisible || PresentationSource.FromVisual(element)?.RootVisual is not FrameworkElement root || RenderRoot(root) is not { } image)
            return null;

        var bounds = ReferenceEquals(element, root)
            ? new Rect(element.RenderSize)
            : element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
        bounds.Scale(image.PixelWidth / root.ActualWidth, image.PixelHeight / root.ActualHeight);
        var left = Math.Max(0, (int)Math.Floor(bounds.Left));
        var top = Math.Max(0, (int)Math.Floor(bounds.Top));
        var right = Math.Min(image.PixelWidth, (int)Math.Ceiling(bounds.Right));
        var bottom = Math.Min(image.PixelHeight, (int)Math.Ceiling(bounds.Bottom));
        return right <= left || bottom <= top ? null
            : EncodePng(new CroppedBitmap(image, new Int32Rect(left, top, right - left, bottom - top)));
    }

    private static RenderTargetBitmap? RenderRoot(FrameworkElement root)
    {
        var scale = PresentationSource.FromVisual(root)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        var width = (int)Math.Ceiling(root.ActualWidth * scale);
        var height = (int)Math.Ceiling(root.ActualHeight * scale);
        if (width <= 0 || height <= 0)
            return null;

        var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        // The renderer leaves out the root of a popup, which has a place of its own on the screen, but not what is in it.
        bitmap.Render(root is Window || VisualTreeHelper.GetChildrenCount(root) == 0 ? root : (Visual)VisualTreeHelper.GetChild(root, 0));
        return bitmap;
    }

    private static byte[]? TryCaptureViaProGpu(Window window)
    {
        try
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "OpenAvalon.Wpf")
                ?.GetType("System.Windows.Media.ProGPU.ProGpuWpfScreenshot");
            var method = type?.GetMethod("TryCapturePng", BindingFlags.Public | BindingFlags.Static);
            return method?.Invoke(null, new object?[] { window }) as byte[];
        }
        catch
        {
            return null;
        }
    }
#endif

#if LIBREWPF
    /// <summary>
    /// The window server's number of the native window that shows this root visual (a Window or the root of an open popup), or
    /// null when ProGPU cannot tell. Titles are not enough: popups and tool windows have none.
    /// </summary>
    private static uint? NativeWindowNumber(Visual rootVisual)
    {
        try
        {
            var method = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "OpenAvalon.Wpf")
                ?.GetType("System.Windows.Media.ProGPU.ProGpuWpfDiagnostics")
                ?.GetMethod("TryGetDesktopWindowSnapshots", BindingFlags.Public | BindingFlags.Static);
            if (method == null || Application.Current == null)
                return null;

            // Each window reports itself and the popups it owns.
            foreach (Window window in Application.Current.Windows)
            {
                var arguments = new object?[] { window, null };
                if (method.Invoke(null, arguments) is not true || arguments[1] is not Array snapshots)
                    continue;

                foreach (var snapshot in snapshots)
                {
                    if (!ReferenceEquals(snapshot.GetType().GetProperty("RootVisual")?.GetValue(snapshot), rootVisual))
                        continue;

                    var native = snapshot.GetType().GetProperty("NativeWindow")?.GetValue(snapshot);
                    return native?.GetType().GetProperty("Handle")?.GetValue(native) is nint handle ? MacWindowCapture.WindowNumber(handle) : null;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    /// <summary>
    /// Crops the element's bounds out of the capture of the native window it is shown in: its Window, or the window of the open
    /// popup around it. A window gives its complete capture, title bar included, and a Popup the complete popup. Null when the
    /// element has no size or is not on screen.
    /// </summary>
    private static byte[]? CaptureElementOnMac(FrameworkElement element)
    {
        // A Popup element only marks the place; its content is shown in a window of its own.
        var isPopup = element is Popup;
        if (element is Popup popup)
        {
            if (!popup.IsOpen || popup.Child is not FrameworkElement child)
                return null;
            element = child;
        }

        var root = PresentationSource.FromVisual(element)?.RootVisual as FrameworkElement ?? Window.GetWindow(element);
        if (root == null || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return null;

        var window = root as Window;
        var number = NativeWindowNumber(root);
        if (number == null && window == null)
            return null;

        var origin = element.TransformToAncestor(root).Transform(new Point(0, 0));

        // The window arranges its visual child to exactly the client area, so that layout slot is the client height
        // whatever margin the template or the content has. A popup has no title bar.
        var clientHeight = window == null ? root.ActualHeight
            : VisualTreeHelper.GetChildrenCount(window) > 0 && VisualTreeHelper.GetChild(window, 0) is FrameworkElement client
                ? LayoutInformation.GetLayoutSlot(client).Height
                : 0;
        return MacWindowCapture.CapturePng(number, window?.Title,
            CropGeometry.CaptureRegion(isPopup || ReferenceEquals(element, root), (origin.X, origin.Y),
                (element.ActualWidth, element.ActualHeight), root.ActualHeight, clientHeight),
            (root.ActualWidth, root.ActualHeight));
    }
#endif

    private byte[]? CaptureScreenshotOnUiThread(string? elementId, string? selector)
    {
        if (string.IsNullOrWhiteSpace(elementId) && !string.IsNullOrWhiteSpace(selector))
        {
            elementId = ResolveElementIdBySelector(selector);
        }

        if (!string.IsNullOrWhiteSpace(elementId))
        {
            var element = _treeWalker.FindElementById(elementId);
            var target = element == null ? null : _treeWalker.ResolveElementByStableId(element.Id);
            var webViewBytes = TryCaptureWebView2Screenshot(target);
            if (webViewBytes != null)
                return webViewBytes;

#if LIBREWPF
            if (target is FrameworkElement macFe && OperatingSystem.IsMacOS())
            {
                var macBytes = CaptureElementOnMac(macFe);
                if (macBytes != null)
                    return macBytes;

                // The main window is no answer for another window or a popup: report that the capture failed.
                if (macFe is Window or Popup || PresentationSource.FromVisual(macFe)?.RootVisual is { } root and not Window)
                    return null;
            }

            // The part of its window or popup, at the scale the screen shows it: a phone scales inside the window.
            if (target is FrameworkElement portableFe && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
                return CapturePortableElement(portableFe);
#endif
            if (target is FrameworkElement fe)
            {
                var bytes = CaptureElementScreenshot(fe);
                if (bytes != null)
                    return bytes;
            }
        }

        return CapturePrimaryWindowScreenshot();
    }

    private string? ResolveElementIdBySelector(string selector)
    {
        var normalized = selector.Trim();
        if (normalized.StartsWith("#", StringComparison.Ordinal))
            return normalized[1..];

        var roots = _treeWalker.WalkTree();
        foreach (var root in roots)
        {
            var match = FindBySelector(root, normalized);
            if (!string.IsNullOrWhiteSpace(match))
                return match;
        }

        return null;
    }

    private static string? FindBySelector(ElementInfo element, string selector)
    {
        if (MatchesSelector(element, selector))
            return element.Id;

        if (element.Children == null)
            return null;

        foreach (var child in element.Children)
        {
            var found = FindBySelector(child, selector);
            if (!string.IsNullOrWhiteSpace(found))
                return found;
        }

        return null;
    }

    private static bool MatchesSelector(ElementInfo element, string selector)
    {
        if (string.IsNullOrWhiteSpace(selector))
            return false;

        if (selector.StartsWith("#", StringComparison.Ordinal))
            return string.Equals(element.Id, selector[1..], StringComparison.OrdinalIgnoreCase);

        if (selector.StartsWith("[name='", StringComparison.OrdinalIgnoreCase) && selector.EndsWith("']", StringComparison.Ordinal))
        {
            var value = selector[7..^2];
            if (element.NativeProperties != null
                && element.NativeProperties.TryGetValue("name", out var name)
                && !string.IsNullOrWhiteSpace(name))
                return string.Equals(name, value, StringComparison.OrdinalIgnoreCase);
        }

        if ((selector.StartsWith("[automationid='", StringComparison.OrdinalIgnoreCase)
             || selector.StartsWith("[automationId='", StringComparison.OrdinalIgnoreCase))
            && selector.EndsWith("']", StringComparison.Ordinal))
        {
            var value = selector[15..^2];
            return string.Equals(element.AutomationId, value, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static byte[]? TryCaptureWebView2Screenshot(DependencyObject? target)
    {
        try
        {
            if (target == null)
                return null;

            var webView2Type = FindType("Microsoft.Web.WebView2.Wpf.WebView2");
            if (webView2Type == null || !webView2Type.IsInstanceOfType(target))
                return null;

            var coreWebView2 = webView2Type.GetProperty("CoreWebView2", BindingFlags.Public | BindingFlags.Instance)?.GetValue(target);
            if (coreWebView2 == null)
                return null;

            var imageFormatType = FindType("Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat");
            if (imageFormatType == null)
                return null;

            var pngFormat = Enum.Parse(imageFormatType, "Png");
            var capturePreviewAsync = coreWebView2.GetType().GetMethod("CapturePreviewAsync", [imageFormatType, typeof(Stream)]);
            if (capturePreviewAsync == null)
                return null;

            var stream = new MemoryStream();
            if (capturePreviewAsync.Invoke(coreWebView2, [pngFormat, stream]) is not Task task)
                return null;

            if (!task.Wait(TimeSpan.FromSeconds(3)))
                return null;

            using (stream)
            {
                task.GetAwaiter().GetResult();
                return stream.Length > 0 ? stream.ToArray() : null;
            }
        }
        catch
        {
            return null;
        }
    }

    private static Type? FindType(string typeName)
    {
        var type = Type.GetType(typeName, false, true);
        if (type != null)
            return type;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            type = assembly.GetType(typeName, false, true);
            if (type != null)
                return type;
        }

        return null;
    }

    private static object GetWebViewContextsOnUiThread()
    {
        var webViewType = FindType("Microsoft.Web.WebView2.Wpf.WebView2");
        if (webViewType == null)
            return new { contexts = Array.Empty<object>() };

        var contexts = new List<object>();
        foreach (var window in Application.Current?.Windows.OfType<Window>() ?? Enumerable.Empty<Window>())
        {
            foreach (var webView in EnumerateDescendants(window).Where(d => webViewType.IsInstanceOfType(d)))
            {
                var name = (webView as FrameworkElement)?.Name;
                var automationId = (webView as FrameworkElement) != null
                    ? Automation.AutomationProperties.GetAutomationId((FrameworkElement)webView)
                    : null;
                var id = !string.IsNullOrWhiteSpace(automationId) ? automationId : name ?? $"webview-{contexts.Count + 1}";
                contexts.Add(new { id, type = "webview2", title = name ?? id });
            }
        }

        return new { contexts };
    }

    private static byte[]? CaptureWebViewScreenshotOnUiThread(string? contextId)
    {
        var webViewType = FindType("Microsoft.Web.WebView2.Wpf.WebView2");
        if (webViewType == null)
            return null;

        var webViews = Application.Current?.Windows
            .OfType<Window>()
            .SelectMany(EnumerateDescendants)
            .Where(d => webViewType.IsInstanceOfType(d))
            .ToList() ?? new List<DependencyObject>();

        if (webViews.Count == 0)
            return null;

        var target = webViews.FirstOrDefault(w =>
        {
            if (string.IsNullOrWhiteSpace(contextId))
                return true;
            var fe = w as FrameworkElement;
            var automationId = fe != null ? Automation.AutomationProperties.GetAutomationId(fe) : null;
            return string.Equals(automationId, contextId, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(fe?.Name, contextId, StringComparison.OrdinalIgnoreCase);
        });

        return TryCaptureWebView2Screenshot(target);
    }

    private static IEnumerable<DependencyObject> EnumerateDescendants(DependencyObject root)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            yield return current;
            var count = VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < count; i++)
            {
                queue.Enqueue(VisualTreeHelper.GetChild(current, i));
            }
        }
    }

    private static object? SendWebViewCdpCommandOnUiThread(string? contextId, string method, JsonElement? @params)
    {
        var webViewType = FindType("Microsoft.Web.WebView2.Wpf.WebView2");
        if (webViewType == null)
            return null;

        var target = Application.Current?.Windows
            .OfType<Window>()
            .SelectMany(EnumerateDescendants)
            .FirstOrDefault(d =>
            {
                if (!webViewType.IsInstanceOfType(d))
                    return false;
                if (string.IsNullOrWhiteSpace(contextId))
                    return true;
                var fe = d as FrameworkElement;
                var automationId = fe != null ? Automation.AutomationProperties.GetAutomationId(fe) : null;
                return string.Equals(automationId, contextId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(fe?.Name, contextId, StringComparison.OrdinalIgnoreCase);
            });
        if (target == null)
            return null;

        var core = webViewType.GetProperty("CoreWebView2", BindingFlags.Public | BindingFlags.Instance)?.GetValue(target);
        if (core == null)
            return null;

        if (string.Equals(method, "Runtime.evaluate", StringComparison.OrdinalIgnoreCase))
        {
            if (!@params.HasValue || !@params.Value.TryGetProperty("expression", out var exprProp))
                return new { error = "Missing params.expression for Runtime.evaluate" };

            var expression = exprProp.GetString() ?? string.Empty;
            var execute = core.GetType().GetMethod("ExecuteScriptAsync", [typeof(string)]);
            if (execute == null)
                return null;

            var task = execute.Invoke(core, [expression]) as Task<string>;
            var result = task?.GetAwaiter().GetResult();
            return new { result = new { value = result } };
        }

        return new { error = $"Unsupported CDP method: {method}" };
    }

    private static byte[]? CaptureElementScreenshot(FrameworkElement element)
    {
        var width = (int)Math.Ceiling(element.ActualWidth);
        var height = (int)Math.Ceiling(element.ActualHeight);
        if (width <= 0 || height <= 0)
            return null;

        var source = PresentationSource.FromVisual(element);
        var dpiX = 96.0;
        var dpiY = 96.0;
        if (source?.CompositionTarget != null)
        {
            dpiX = 96.0 * source.CompositionTarget.TransformToDevice.M11;
            dpiY = 96.0 * source.CompositionTarget.TransformToDevice.M22;
        }

        var rtb = new RenderTargetBitmap(width, height, dpiX, dpiY, PixelFormats.Pbgra32);
        rtb.Render(element);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    // CA1416 cannot follow an OperatingSystem.IsLinux() guard into a lambda, so calling
    // LinuxNativeInput (which is [SupportedOSPlatform("linux")]) directly inside Task.Run reports the
    // call site as reachable on Windows. Attributed wrappers keep the platform contract explicit and
    // let the analyzer see it - the callers are still guarded by OperatingSystem.IsLinux().
    [SupportedOSPlatform("linux")]
    private static Task<bool> LinuxPressDownAsync(double x, double y)
        => Task.Run(() => LinuxNativeInput.TryMousePressDown(x, y));

    [SupportedOSPlatform("linux")]
    private static Task<bool> LinuxMoveAsync(double x, double y)
        => Task.Run(() => LinuxNativeInput.TryMouseMove(x, y));

    [SupportedOSPlatform("linux")]
    private static Task<bool> LinuxReleaseAsync(double x, double y)
        => Task.Run(() => LinuxNativeInput.TryMouseRelease(x, y));

}
