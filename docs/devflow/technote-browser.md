# DevFlow in a browser: a proposal

Status: not built. The LibreWpf agent runs on the desktop, Android and iOS. This note says why it does not run in an
OpenAvalon app in a browser, and what it would take.

## Why not as it is

- **No server.** The agent listens on a TCP port (`AgentHttpServer` uses `TcpListener`). A page cannot listen; .NET for
  WebAssembly throws `PlatformNotSupportedException` for it. A page can only connect outwards.
- **One thread.** Routes run on the thread pool and wait for the UI thread. In a browser both are the same thread, and
  the dispatcher runs only when an animation frame pumps it, so nothing may wait synchronously. A page that is not
  visible gets no frames and answers nothing.
- **No screenshot from inside.** `RenderTargetBitmap` waits for the GPU to hand the pixels back. WebGPU does that only
  after the script has returned to the browser.
- **No nested loop.** `ShowDialog` is not available there, so the early answer for modal dialogs is not needed.

## Proposal

The page connects to a relay on the developer's machine, and the relay is the server the tools talk to.

```text
tool -- HTTP --> relay (127.0.0.1:9355) -- WebSocket --> agent in the page
```

1. **Transport.** Split `AgentHttpServer` into the route table and the listener. The table gets a method that takes an
   `HttpRequest` and returns an `HttpResponse`; the listener and the new WebSocket client both call it. The change is in
   `external/maui-labs`, so it belongs upstream or adds to what the fork carries.
2. **Relay.** The broker (`LeXtudio.DevFlow.Broker`) already accepts WebSocket connections from agents and gives them
   ports. It would open the HTTP port for an agent that cannot, and pass each request on as one JSON message with an id.
   Tools need no change.
3. **Agent.** Start only when the page's address asks for it (`?devflow=<port>`), and connect to the loopback address
   only. The relay must check the `Origin` header, or any page the developer visits could connect.
4. **Screenshot.** Answer `not_supported` with a hint. Whoever drives the page has the browser's own screenshot
   (Playwright, the DevTools protocol).

The route table is the larger part of the work. The rest is one class in the agent and one in the broker.

## Until then

Drive the page with a browser automation tool and read the console. For anything that is not specific to the browser,
debug the Android or iOS build of the same app: it uses the same window host.
