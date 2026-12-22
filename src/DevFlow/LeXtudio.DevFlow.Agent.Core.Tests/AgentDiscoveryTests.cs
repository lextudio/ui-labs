using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using LeXtudio.DevFlow.Broker;
using LeXtudio.DevFlow.Driver;
using Microsoft.Maui.Cli.DevFlow.Broker;
using Microsoft.Maui.DevFlow.Agent.Core;
using Xunit;

namespace LeXtudio.DevFlow.Agent.Core.Tests;

/// <summary>How a client finds a desktop agent: the port it really uses, and its status as the broker reads it.</summary>
public sealed class AgentDiscoveryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PortInUse_AgentListensOnAnotherPortAndReportsIt()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var taken = ((IPEndPoint)other.LocalEndpoint).Port;

        using var service = new StubAgentService([], new AgentOptions { Port = taken });
        service.Start();

        Assert.NotEqual(taken, service.Port);
        using var client = new AgentClient("127.0.0.1", service.Port);
        var status = await client.GetStatusAsync(Token);
        Assert.Equal(service.Port, status!.Port);
    }

    [Fact]
    public async Task IosBridge_RegistersDesktopAgentWithItsIdentity()
    {
        using var service = new StubAgentService([], new AgentOptions { Port = AgentTestHarness.GetFreePort() });
        service.Start();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var broker = new BrokerServer(AgentTestHarness.GetFreePort()) { PersistState = false };
        var run = broker.RunAsync(stop.Token);
        try
        {
            // The device's end of the USB connection is replaced by a socket to the agent in this process.
            broker.AttachIosDevice("DEVICE-A", 9223, null, "net10.0-ios", async cancellationToken =>
            {
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, service.Port, cancellationToken);
                return client.GetStream();
            });

            AgentRegistration[]? agents = null;
            for (var i = 0; i < 300 && agents is not { Length: 1 }; i++)
            {
                await Task.Delay(100, Token);
                agents = await BrokerClient.ListAgentsAsync(broker.Port);
            }

            var agent = Assert.Single(agents!);
            Assert.Equal("Stub", agent.AppName);
            Assert.Equal("stub", agent.Framework);
            Assert.Equal(Environment.ProcessId, agent.ProcessId);
            Assert.Equal("DEVICE-A", agent.DeviceId);

            // The registered port leads through the bridge to the agent.
            using var bridged = new AgentClient("127.0.0.1", agent.Port);
            Assert.Equal(service.Port, (await bridged.GetStatusAsync(Token))!.Port);

            var detach = new JsonObject { ["udid"] = "DEVICE-A" };
            Assert.True((await IosDevices.SendAsync(broker.Port, "detach", detach)).Success);
            Assert.False((await IosDevices.SendAsync(broker.Port, "detach", detach)).Success);
            Assert.False((await IosDevices.SendAsync(broker.Port, "attach", new JsonObject { ["udid"] = "NOT-CONNECTED" })).Success);
        }
        finally
        {
            stop.Cancel();
            await run.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        }
    }

    [Fact]
    public async Task Client_DoesNotFollowRedirects()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var answer = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(Token);
            var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096], Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{port}/elsewhere\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), Token);
        }, Token);

        using var http = AgentHttpClient.Create(TimeSpan.FromSeconds(5));
        using var response = await http.GetAsync($"http://127.0.0.1:{port}/api/v1/agent/status", Token);
        await answer;

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
    }
}
