# ui-labs: building DevFlow

The repository is `lextudio/ui-labs`; older checkouts and links call it `wpf-labs`. DevFlow is the in-process HTTP agent
that lets a tool see and drive a running desktop application. `README.md` says what it can do and how to use the packages;
this file says how to build and test it.

## Before the first build

- **Submodule.** `external/maui-labs` (fork `lextudio/maui-labs`) holds DevFlow sources that the projects here compile:
  the agent's server, the driver, the broker and the Inspector's web page. Without it none of these build:
  `git submodule update --init external/maui-labs`.
- **SDK.** `global.json` asks for the .NET 11 SDK. The projects target `net10.0`, so running tests and sample apps also
  needs the .NET 10 runtime.
- **Credential.** `OpenAvalon.Sdk` and the `OpenAvalon.*` packages come from lextudio's GitHub Packages (`NuGet.config`).
  Run `gh auth refresh -h github.com -s read:packages` and give NuGet that credential for the source `openavalon_github`.
  Only the `LibreWpf` and `LibreWinForms` projects need it. `global.json` pins the version of `OpenAvalon.Sdk`.

## Projects (`src/DevFlow`)

| Project | What it is |
|---|---|
| `LeXtudio.DevFlow.Agent.Core` | The server and everything the agents share, including the rendering recorder |
| `LeXtudio.DevFlow.Agent.LibreWpf`, `.LibreWinForms` | Agents for OpenAvalon WPF and Windows Forms, on every desktop |
| `LeXtudio.DevFlow.Agent.Wpf`, `.WinForms` | Agents for Microsoft's WPF and Windows Forms; run on Windows only |
| `LeXtudio.DevFlow.Agent.Uno`, `.MewUI`, `.Jalium`, `.ProGPU` | Agents for the other frameworks |
| `LeXtudio.DevFlow.Driver`, `.Broker`, `.Inspector`, `.Mcp` | The client library, the process that finds agents, the web page and the MCP server |
| `*DevFlowTestApp` | One sample application for each framework; the integration tests start them |

The Inspector's web page and its JavaScript tests live in the submodule, in
`external/maui-labs/src/Cli/Microsoft.Maui.Cli/DevFlow/Inspector/Web` and `external/maui-labs/src/DevFlow/js/test`.

## Build

Build the project you changed; its references follow.

```bash
dotnet build src/DevFlow/LeXtudio.DevFlow.Agent.LibreWpf/LeXtudio.DevFlow.Agent.LibreWpf.csproj
dotnet build src/DevFlow/LeXtudio.DevFlow.Mcp/LeXtudio.DevFlow.Mcp.csproj   # with the driver, broker and Inspector
```

A project that targets `net10.0-windows` compiles on macOS and Linux with `-p:EnableWindowsTargeting=true`. The WPF agent
sets it itself; the Windows Forms agent does not. `src/labs.slnx` contains such projects, so it does not restore there
without the property.

## Test

```bash
dotnet test --project src/DevFlow/LeXtudio.DevFlow.Agent.Core.Tests/LeXtudio.DevFlow.Agent.Core.Tests.csproj -c Release
(cd external/maui-labs/src/DevFlow/js && node --test test/*.test.mjs)        # the Inspector's page
```

The Core tests need no window. The tests of an agent start its sample application and need a desktop session; those of
`Wpf` and `WinForms` need Windows. `LeXtudio.DevFlow.Agent.LibreWpf.Tests` also holds `WpfAgentIntegrationTests`, which
start the WPF sample and fail outside Windows. `.github/workflows/devflow-linux-input.yml` shows how the Linux input
tests run under Xvfb.

Where the .NET 10 runtime is not next to the SDK (`dotnet test` then ends with "You must install or update .NET"), build
the test project and run its assembly with that runtime. `dotnet` must not find this repository's `global.json`, so start
it from another folder:

```bash
(cd /tmp && ~/.dotnetup/dotnetup dotnet <repository>/src/DevFlow/<tests>/bin/Release/net10.0/<tests>.dll)
```

## Debug an OpenAvalon app on a phone

The LibreWpf agent runs unchanged on Android and iOS, so look into the running app instead of adding log lines and
rebuilding. `tests/WindowLife` in `lextudio/openavalon` takes the agent from a build of this repository:

```bash
dotnet build src/DevFlow/LeXtudio.DevFlow.Agent.LibreWpf -c Release
dotnet build <openavalon>/tests/WindowLife -f net10.0-android -p:DevFlowAgent=$PWD/src/DevFlow/LeXtudio.DevFlow.Agent.LibreWpf/bin/Release/net10.0
adb forward tcp:9355 tcp:9355        # Android only: the iOS simulator shares the Mac's localhost
```

Any other app calls `this.AddWpfDevFlowAgent(new AgentOptions { Port = 9355 })` in `OnStartup`. Then, with
`A=http://127.0.0.1:9355/api/v1`:

```bash
curl $A/ui/tree                                           # ids are the elements' Names, or generated
curl $A/ui/elements/MainBox/properties/ActualWidth        # any public property of the live element
curl -o shot.png $A/ui/screenshot                         # or ?id=<id>, also of a popup
curl $A/agent/lease -d '{"action":"claim","leaseId":"me","holderKind":"agent","label":"me","force":true}'
curl $A/ui/actions/tap -H 'X-DevFlow-Lease: me' -d '{"elementId":"OpenDialog"}'
curl $A/ui/actions/click -H 'X-DevFlow-Lease: me' -d '{"x":233,"y":391}'    # pixels of the surface, as in the screenshot
```

- Actions need the lease, which runs out after 10 seconds without one. `fill`, `key`, `back`, `press`, `drag-move` and
  `release` work as well. A tap that opens a modal dialog answers at once.
- On a physical iPhone the agent listens on the phone only. `dotnet librewpf devflow ios attach --device <udid>
  --device-port 9355` bridges it over USB and prints the port of the Mac to use instead of 9355.
- The screenshot is drawn by the app: system bars, the keyboard, system dialogs and native web views are missing. In a
  Debug build a whole screen takes 3 to 5 seconds, in which the app stands still; an element takes half a second. For
  what the screen shows use `adb exec-out screencap -p` or `xcrun simctl io booted screenshot`.
- Input goes to WPF directly, past the host's touch code. Test touch itself with `adb shell input` or by hand.
- The iOS linker looks for every system framework named in a `DllImport`, also in code that never runs there. Do not name
  a framework iOS lacks, such as `ApplicationServices`.
- In a browser the agent does not run yet: `docs/devflow/technote-browser.md`.

## Packages

A push to `master` that touches `src/DevFlow/**`, the submodule pointer or the workflow makes
`publish-github-packages.yml` pack and publish a new preview to GitHub Packages, so push only when the user asks for it.

A nuget.org release starts from the same workflow, dispatched with a stable version
(`gh workflow run publish-github-packages.yml -f version=0.4.1`). It publishes the 19 packages to GitHub Packages, which
keeps no symbol packages; the run's artifact `nuget-packages` has all 19 `.nupkg` and 19 `.snupkg` files. On the Windows
machine with the signing certificate that artifact is downloaded (`gh run download <run> -n nuget-packages`), signed
(`sign.ps1` takes both kinds) and pushed to nuget.org (`dist.publish2nugetdotorg.bat <folder>`; `nuget push` of a `.nupkg`
takes the `.snupkg` beside it along). Never publish a release without symbols: `.github/check-symbols.ps1` fails the
workflow when an assembly has none that belong to it. First check that nuget.org has every `OpenAvalon.*` package at the version in
`global.json`: the two OpenAvalon agents depend on it. Notes: `docs/release-notes/`. `pack.ps1` packs locally on Windows; its
packages carry the committed input helper, not the one the workflow builds.

A change in `external/maui-labs` is a commit in the fork (branch `rebase/upstream-main`), pushed before the pointer here moves.
