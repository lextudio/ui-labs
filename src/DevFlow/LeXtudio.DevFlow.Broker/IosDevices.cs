using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Maui.Cli.DevFlow.Broker;

namespace LeXtudio.DevFlow.Broker;

/// <summary>
/// Connects the agent of an app on a physical iPhone or iPad to the broker. The agent listens on the device's own
/// loopback only, so the broker bridges a port of this Mac to it over USB and registers it.
/// </summary>
public static class IosDevices
{
    /// <summary>Starts the broker if needed and bridges the device. The app may start later: the broker keeps trying.</summary>
    /// <param name="udid">The device's UDID.</param>
    /// <param name="devicePort">The port the agent listens on, on the device.</param>
    /// <param name="project">Project file, to match the agent to its project.</param>
    /// <param name="tfm">Target framework of the app, such as net10.0-ios.</param>
    public static async Task<(bool Success, string Message)> AttachAsync(
        string udid, int devicePort = 9223, string? project = null, string? tfm = null)
    {
        var brokerPort = await BrokerStarter.EnsureRunningAsync().ConfigureAwait(false);
        if (brokerPort is null)
            return (false, "Failed to start the broker.");

        return await SendAsync(brokerPort.Value, "attach", new JsonObject
        {
            ["udid"] = udid,
            ["agentPort"] = devicePort,
            ["project"] = string.IsNullOrWhiteSpace(project) ? null : Path.GetFullPath(project),
            ["tfm"] = tfm,
        }).ConfigureAwait(false);
    }

    /// <summary>Stops bridging the device.</summary>
    public static async Task<(bool Success, string Message)> DetachAsync(string udid)
    {
        var brokerPort = await BrokerClient.GetRunningBrokerPortAsync().ConfigureAwait(false);
        if (brokerPort is null)
            return (false, "The broker is not running.");

        return await SendAsync(brokerPort.Value, "detach", new JsonObject { ["udid"] = udid }).ConfigureAwait(false);
    }

    internal static async Task<(bool Success, string Message)> SendAsync(int brokerPort, string action, JsonObject request)
    {
        HttpStatusCode status;
        JsonObject body;
        try
        {
            (status, body) = await BrokerClient.PostIosDeviceAsync(brokerPort, action, request).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (false, $"The broker did not complete 'ios {action}': {ex.Message}");
        }

        var error = body["error"]?.GetValue<string>();
        if (status == HttpStatusCode.NotFound && error == "Not found")
        {
            // The broker's answer to a route it does not know. It may serve other apps, so it is not stopped here.
            return (false, $"The running broker is too old for 'ios {action}'. Stop it (this disconnects its apps) and attach again.");
        }

        if (status != HttpStatusCode.OK)
            return (false, error ?? $"'ios {action}' failed with status {(int)status}.");

        var udid = body["udid"]?.GetValue<string>();
        if (action == "attach")
        {
            return (true, $"Attached {udid}: port {body["agentPort"]} of the device is at 127.0.0.1:{body["localPort"]}. " +
                "'devflow broker list' shows the app once its agent runs.");
        }

        return body["detached"]?.GetValue<bool>() == true
            ? (true, $"Detached {udid}.")
            : (false, $"{udid} was not attached.");
    }
}
