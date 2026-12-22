using Microsoft.Maui.Cli.DevFlow.Broker;

namespace LeXtudio.DevFlow.Broker;

/// <summary>Starts the broker and waits until it answers.</summary>
public static class BrokerStarter
{
    /// <summary>
    /// Returns the port of the running broker, starting one if needed, or null when it does not come up.
    /// <see cref="BrokerClient.EnsureBrokerRunningAsync"/> gives a new broker 5 seconds. Its HttpListener looks up this
    /// computer's own name first, and where that name does not resolve, macOS takes just those 5 seconds to say so.
    /// </summary>
    public static async Task<int?> EnsureRunningAsync()
    {
        var port = await BrokerClient.EnsureBrokerRunningAsync().ConfigureAwait(false);
        for (var i = 0; port is null && i < 20; i++)
        {
            await Task.Delay(500).ConfigureAwait(false);
            port = await BrokerClient.GetRunningBrokerPortAsync().ConfigureAwait(false);
        }

        return port;
    }
}
