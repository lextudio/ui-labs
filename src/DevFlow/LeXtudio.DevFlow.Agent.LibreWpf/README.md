# LeXtudio.DevFlow.Agent.Wpf.OpenAvalon

DevFlow runtime package for WPF applications built with OpenAvalon (`OpenAvalon.Sdk`), on Windows, macOS and Linux.

This package builds on `LeXtudio.DevFlow.Agent.Core` and shares source files with `LeXtudio.DevFlow.Agent.Wpf`, adding OpenAvalon-specific rendering, input, and diagnostic support.

## Install

```powershell
dotnet add package LeXtudio.DevFlow.Agent.Wpf.OpenAvalon
```

OpenAvalon packages come from lextudio GitHub Packages; map `OpenAvalon.*` and this package to that source in
your NuGet.config.

## Usage

```csharp
using LeXtudio.DevFlow.Agent.Wpf;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        this.AddWpfDevFlowAgent();
    }
}
```

## Menu and popup diagnostics

The LibreWPF agent exposes a `wpf.menu-popup-diagnostics` invoke action for diagnosing popup placement, DPI conversion, monitor selection, mouse hit-testing, and LibreWPF menu logs from a running application.

## Screenshots of dialogs and popups on macOS

`GET /api/v1/ui/screenshot?id=<id>` captures the native window an element is shown in. The id of a window gives the complete window with its title bar. Open popups (drop-downs, context menus, submenus, tooltips) are listed as `PopupRoot` at the top level of `/api/v1/ui/tree`, after the windows; that id gives the complete popup, and an element inside one is cropped out of it. A window or popup that is not on screen gives an error. A screenshot of a window does not include the popups over it.

## Frame times and drawing quality

On an OpenAvalon version that publishes WPF's trace events, the agent offers the `openavalon.rendering` extension. The Inspector shows it as the **Rendering** tab, and the MCP server as the `devflow_rendering_*` tools. The recorder is off until somebody reads, and stops 10 seconds after the last read.

| Route under `/api/v1/ext/openavalon.rendering` | Returns |
| --- | --- |
| `GET summary?budget=16.7` | Frames per second, frames over the budget, missed refreshes, average time of each stage, and the stage to blame |
| `GET frames?after=<sequence>&limit=<n>` | One record per presented frame. Continue with the returned `last` |
| `POST details` with `{"seconds": 5}`, then `GET details` | What each element cost to measure, arrange and draw, and `layoutStarts`: which of the application's methods made WPF lay out again. Recording slows the application |
| `POST details/stop` | Stops that recording early |
| `GET trace` | Recorded stages and elements as a Chrome trace for [ui.perfetto.dev](https://ui.perfetto.dev) |
| `GET explain?element=<id>` | Position and scale in device pixels, the properties that decide sharpness, and findings |
| `GET capture?window=<n>` | The window's content as the renderer draws it (PNG, without the title bar) |

The budget is one refresh of the window's display, and `missedRefreshes` counts the refreshes that got no frame although an animation wanted one. `missedWithinBudget` is the part whose work would have fitted: the frames were late, not slow, so look at the frame pacing or the load of the system. Both need an OpenAvalon version that reports the display's refreshes, which so far happens only on macOS. Elsewhere `displayHz` and the two counts are `null`, and the budget is 16.7 ms.

On Windows the native renderer (MIL) draws on a thread of its own, and only the UI thread's part of a frame is timed: `hasRendererStages` is `false`, `render` and `present` stay 0, and all windows of one UI thread count as one window with a negative number. `capture` needs the managed renderer. With an OpenAvalon version that has the switch, start the application with `OPENAVALON_WINDOWS_MANAGED_RENDERER=1` to draw with the managed renderer and get every stage.

An idle window presents no frames, because WPF draws only when something changes. With `EnableProfiler`, the profiler's `fps` is the number of frames really presented instead of an estimate.

## Related Packages

- [LeXtudio.DevFlow.Agent.Core](https://www.nuget.org/packages/LeXtudio.DevFlow.Agent.Core)
- [LeXtudio.DevFlow.Driver](https://www.nuget.org/packages/LeXtudio.DevFlow.Driver)
