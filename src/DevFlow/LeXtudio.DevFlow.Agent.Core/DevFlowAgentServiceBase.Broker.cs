using Microsoft.Maui.DevFlow.Agent.Core;

namespace LeXtudio.DevFlow.Agent.Core;

public abstract partial class DevFlowAgentServiceBase
{
    private readonly object _registrationGate = new();
    private Task? _registering;
    private bool _registrationStopped;

    /// <summary>The port of the broker to register with, or null to stay out of its list.</summary>
    protected virtual int? BrokerPort => BrokerRegistration.DefaultBrokerPort;

    /// <summary>
    /// Announces this agent to the broker, so that clients find it by name whichever port it listens on. Without a
    /// broker the registration keeps trying in the background and succeeds once one starts.
    /// </summary>
    /// <remarks>
    /// Upstream registers before it starts the server and lets the broker choose the port, which holds up the app for
    /// as long as 5 seconds. Here the server starts first and the broker is told the port in use.
    /// </remarks>
    private void RegisterWithBroker()
    {
        if (!_server.IsRunning || BrokerPort is not { } brokerPort)
            return;

        lock (_registrationGate)
        {
            if (!_registrationStopped)
                _registering = Task.Run(() => RegisterWithBrokerAsync(brokerPort));
        }
    }

    private async Task RegisterWithBrokerAsync(int brokerPort)
    {
        try
        {
            var metadata = DevFlowAgentHost.ReadAssemblyMetadata();
            SetSessionId(metadata.SessionId);
            var registration = new BrokerRegistration(
                metadata.Project ?? "unknown", metadata.Tfm ?? "unknown", PlatformName, AppDisplayName, metadata.SessionId, brokerPort)
            {
                CurrentPort = Port,
            };
            SetBrokerRegistration(registration);
            await registration.TryRegisterAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[LeXtudio.DevFlow.Agent] Broker registration failed: {ex.Message}");
        }
    }

    /// <summary>Takes the agent out of the broker's list. The server may be stopped without being disposed.</summary>
    protected override Task StopBackendAsync()
        // Off the caller's thread, usually the UI thread of an app that is closing: saying goodbye can take a second.
        => Task.Run(StopBrokerRegistration);

    private void StopBrokerRegistration()
    {
        Task? registering;
        lock (_registrationGate)
        {
            _registrationStopped = true;
            registering = _registering;
        }

        // A connection that opens after Dispose would stay open, so an attempt under way ends first (3 seconds at most).
        registering?.Wait();
        _brokerRegistration?.Dispose();
    }
}
