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

## Related Packages

- [LeXtudio.DevFlow.Agent.Core](https://www.nuget.org/packages/LeXtudio.DevFlow.Agent.Core)
- [LeXtudio.DevFlow.Driver](https://www.nuget.org/packages/LeXtudio.DevFlow.Driver)
