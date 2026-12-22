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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Agent_IsInTheBrokersListWhileItRuns(bool dispose)
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var broker = new BrokerServer(AgentTestHarness.GetFreePort()) { PersistState = false };

        // The agent starts first: it must not wait for the broker, and must find it later.
        using var service = new StubAgentService(
            [], new AgentOptions { Port = ((IPEndPoint)other.LocalEndpoint).Port }, broker.Port);
        service.Start();
        var run = broker.RunAsync(stop.Token);
        try
        {
            var agent = Assert.Single(await WaitForAgentsAsync(broker, 1));
            Assert.Equal("Stub", agent.AppName);
            Assert.Equal("stub", agent.Framework);
            Assert.Equal(Environment.ProcessId, agent.ProcessId);
            Assert.Equal(service.Port, agent.Port);

            if (dispose)
                service.Dispose();
            else
                await service.StopAsync();
            Assert.Empty(await WaitForAgentsAsync(broker, 0));
        }
        finally
        {
            stop.Cancel();
            await run.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        }
    }

    /// <summary>A broker can take over 5 seconds to start, and an agent retries every 15 seconds at most.</summary>
    private static async Task<AgentRegistration[]> WaitForAgentsAsync(BrokerServer broker, int count)
    {
        AgentRegistration[]? agents = null;
        for (var i = 0; i < 300 && agents?.Length != count; i++)
        {
            await Task.Delay(100, Token);
            agents = await BrokerClient.ListAgentsAsync(broker.Port);
        }

        return agents ?? throw new InvalidOperationException("The broker did not answer.");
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

            var agent = Assert.Single(await WaitForAgentsAsync(broker, 1));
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
    public async Task Client_ActsOnTheAppAndGivesTheLeaseBack()
    {
        using var service = new StubAgentService([], new AgentOptions { Port = AgentTestHarness.GetFreePort() });
        service.Start();
        using var client = new AgentClient("127.0.0.1", service.Port);
        Assert.True(await client.TapAsync("any", Token));

        // Another client, as the next run of a command-line tool is.
        async Task<bool> OtherMayActAsync()
        {
            using var http = new HttpClient();
            using var claim = new StringContent("""{"action":"claim","leaseId":"other","holderKind":"cli"}""", Encoding.UTF8, "application/json");
            using var response = await http.PostAsync($"http://127.0.0.1:{service.Port}/api/v1/agent/lease", claim, Token);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["youHold"]!.GetValue<bool>();
        }

        Assert.False(await OtherMayActAsync());
        DevFlowMutation.ReleaseAll();
        Assert.True(await OtherMayActAsync());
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
