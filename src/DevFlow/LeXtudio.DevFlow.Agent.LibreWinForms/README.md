# LeXtudio.DevFlow.Agent.WinForms.OpenAvalon

LibreWinForms DevFlow runtime package for instrumenting LibreWinForms applications — WinForms-shaped apps
rendered on the ProGPU/Silk.NET backend, so they run on macOS and Linux as well as Windows.

This package builds on `LeXtudio.DevFlow.Agent.Core` and compiles the same source files as
`LeXtudio.DevFlow.Agent.WinForms`, so the HTTP surface, element model, and `[DevFlowAction]` support match
the desktop WinForms agent.

## Install

```bash
dotnet add package LeXtudio.DevFlow.Agent.WinForms.OpenAvalon
```

## Usage

```csharp
using System.Windows.Forms;
using LeXtudio.DevFlow.Agent.WinForms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        var form = new MainForm();
        var context = new ApplicationContext(form);
        context.AddWinFormsDevFlowAgent(new AgentOptions { Port = 9223 });

        Application.Run(context);
    }
}
```

The agent serves the same endpoints as the other DevFlow agents — `GET /api/v1/agent/status`,
`GET /api/v1/ui/tree`, `GET /api/v1/ui/elements/{id}`, `POST /api/v1/ui/actions/tap`, and so on.

## Relationship to the WinForms agent

The two agents share source rather than a package, so behavior can diverge. Where LibreWinForms cannot
match desktop WinForms today, the shared code uses a `LIBREWINFORMS` conditional compilation symbol, the
same mechanism the LibreWPF agent uses with `LIBREWPF`.

Input is where they differ. The desktop agent injects Win32 input; this one delivers events through
`LibreControlHosting.DispatchInput`, the entry point that OpenAvalon's own windows use.

## Input

The pointer and keyboard actions run in-process on Windows, macOS and Linux. They need no operating system permission
and also work when the session is locked or another application is in front. Hit testing, capture, focus and the event
order are those of real input.

| Endpoint (`/api/v1/ui/actions/...`) | Behavior |
|---|---|
| `click`, `press`, `drag-move`, `release` | `x`, `y`, `button` (`left`, `right`, `middle`), `clickCount`. Several buttons can be held; `drag-move` and `release` use the last one pressed unless `button` names another. |
| `drag` | `fromId` or `fromX`/`fromY`; `toId`, `toX`/`toY` or `dx`/`dy`; `steps`. |
| `move`, `right-tap`, `tap` | `tap` clicks the middle of the element. A control that the pointer cannot reach (covered or scrolled away) is activated through its own API, and `simulationMode` says `semantic`. A container with a child in its middle is only focused; tap the child. |
| `scroll` | Scrolls an auto-scrolling panel; turns the wheel over any other control. A positive `deltaY` scrolls down, 120 is one notch. |
| `key` | `key` takes modifiers (`ctrl+a`, `shift+Down`, `Enter`, `F2`); `text` is typed character by character. Without `elementId` the focused control gets it. |
| `keydown`, `keyup` | Hold a key. A held modifier applies to the pointer too: a Shift+click is `keydown` `shift`, `click`, `keyup` `shift`. |

`global: false` means client coordinates of the active form, the ones its elements have in the tree. The default is screen
coordinates, which also reach other windows and open menus, and a window's `screenX` and `screenY` framework properties are its origin on the screen.

A failed action answers `success: false` with a `reason`. An exception in the application's handler is returned in
`exception`. A window behind a modal dialog refuses input, as it would for a user. An action whose handler is still
running after three seconds, such as a click that opened a modal dialog, answers with `pending: true`.

## Tree

Rows of a `ListView` or `ListBox` that are in sight, and the items of a menu or tool bar, are elements of their own, with
ids such as `Files.item[3]` and `MainMenu.FileMenu`, and can be tapped by id. Open menus and drop-downs are roots of the
tree next to the forms, with bounds in their own window. At most 200 rows are reported for one list; a virtual list in
an icon view reports only those among its first 200 rows.

## Build notes

This package is built with `OpenAvalon.Sdk` (`UseWindowsForms`) for `net10.0`, and depends on OpenAvalon's Windows
Forms package at the SDK's version. Applications use `OpenAvalon.Sdk` too; it supplies the platform bootstrap a host
app needs at startup.

See [the main DevFlow README](../README.md) for the endpoint table and the other agent packages.