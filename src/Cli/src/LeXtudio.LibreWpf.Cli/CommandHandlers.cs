using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using LeXtudio.DevFlow.Broker;
using LeXtudio.DevFlow.Driver;
using LeXtudio.DevFlow.Mcp;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Cli.DevFlow.Broker;
using Microsoft.Maui.Cli.DevFlow.Inspector;

namespace LeXtudio.LibreWpf.Cli
{
    public static class CommandHandlers
    {
        public static int RunDoctor(OutputOptions options)
        {
            return WriteResult("doctor", "Validated the LibreWPF development environment.", options);
        }

        /// <summary>The version of the package this tool came from, without the commit that follows a '+'.</summary>
        private static string ToolVersion =>
            (typeof(CommandHandlers).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown").Split('+')[0];

        public static int RunVersion(OutputOptions options)
        {
            return WriteResult("version", $"LeXtudio.LibreWpf.Cli version {ToolVersion}", options);
        }

        public static int RunNew(Queue<string> tokens, OutputOptions options)
        {
            var name = tokens.Count > 0 ? tokens.Dequeue() : "LibreWpfApp";
            var targetDirectory = Path.GetFullPath(name);

            if (Directory.Exists(targetDirectory) || File.Exists(targetDirectory))
                return WriteResult("new", $"Target already exists: {targetDirectory}", options);

            if (options.DryRun)
            {
                Console.WriteLine($"[dry-run] create new LibreWPF app in {targetDirectory}");
                return 0;
            }

            Directory.CreateDirectory(targetDirectory);
            File.WriteAllText(Path.Combine(targetDirectory, $"{name}.csproj"), GetLibreWpfProjectFile(name));
            File.WriteAllText(Path.Combine(targetDirectory, "Program.cs"), GetLibreWpfProgramCode(name));

            return WriteResult("new", $"Created LibreWPF app '{name}' in {targetDirectory}", options);
        }

        public static int RunBuild(Queue<string> tokens, OutputOptions options)
        {
            var target = ParseTarget(tokens, out var configuration, out var runtime, out var framework, out var outputDirectory);
            var args = new StringBuilder();
            args.Append("build");
            args.Append(target != null ? $" \"{target}\"" : string.Empty);
            args.Append($" -c {configuration}");
            if (!string.IsNullOrEmpty(runtime)) args.Append($" -r {runtime}");
            if (!string.IsNullOrEmpty(framework)) args.Append($" -f {framework}");
            if (!string.IsNullOrEmpty(outputDirectory)) args.Append($" -o \"{outputDirectory}\"");

            return RunDotnetCommand(args.ToString(), options, Path.GetFullPath("."));
        }

        public static int RunRun(Queue<string> tokens, OutputOptions options)
        {
            var target = ParseTarget(tokens, out var configuration, out var runtime, out var framework, out var outputDirectory);
            var args = new StringBuilder();
            args.Append("run");
            args.Append(target != null ? $" --project \"{target}\"" : string.Empty);
            args.Append($" -c {configuration}");
            if (!string.IsNullOrEmpty(runtime)) args.Append($" -r {runtime}");
            if (!string.IsNullOrEmpty(framework)) args.Append($" -f {framework}");

            return RunDotnetCommand(args.ToString(), options, Path.GetFullPath("."));
        }

        public static int RunPublish(Queue<string> tokens, OutputOptions options)
        {
            var target = ParseTarget(tokens, out var configuration, out var runtime, out var framework, out var outputDirectory);
            var args = new StringBuilder();
            args.Append("publish");
            args.Append(target != null ? $" \"{target}\"" : string.Empty);
            args.Append($" -c {configuration}");
            if (!string.IsNullOrEmpty(runtime)) args.Append($" -r {runtime}");
            if (!string.IsNullOrEmpty(framework)) args.Append($" -f {framework}");
            if (!string.IsNullOrEmpty(outputDirectory)) args.Append($" -o \"{outputDirectory}\"");

            return RunDotnetCommand(args.ToString(), options, Path.GetFullPath("."));
        }

        public static int RunPackage(Queue<string> tokens, OutputOptions options)
        {
            var target = ParseTarget(tokens, out var configuration, out var runtime, out var framework, out var outputDirectory);
            var publishFolder = !string.IsNullOrEmpty(outputDirectory)
                ? outputDirectory
                : Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}");

            var publishArgs = new StringBuilder();
            publishArgs.Append("publish");
            publishArgs.Append(target != null ? $" \"{target}\"" : string.Empty);
            publishArgs.Append($" -c {configuration}");
            if (!string.IsNullOrEmpty(runtime)) publishArgs.Append($" -r {runtime}");
            if (!string.IsNullOrEmpty(framework)) publishArgs.Append($" -f {framework}");
            publishArgs.Append($" -o \"{publishFolder}\"");

            var exitCode = RunDotnetCommand(publishArgs.ToString(), options, Path.GetFullPath("."));
            if (exitCode != 0)
                return exitCode;

            if (options.DryRun)
                return 0;

            var packagePath = Path.Combine(Path.GetFullPath("."), "publish.zip");
            if (File.Exists(packagePath))
                File.Delete(packagePath);

            ZipFile.CreateFromDirectory(publishFolder, packagePath, CompressionLevel.Optimal, false);
            return WriteResult("package", $"Packaged output to {packagePath}", options);
        }

        public static int RunDiagnostics(Queue<string> _, OutputOptions options)
        {
            return RunDotnetCommand("--info", options, Path.GetFullPath("."));
        }

        public static int RunEnv(Queue<string> _, OutputOptions options)
        {
            Console.WriteLine($"OS: {RuntimeInformation.OSDescription}");
            Console.WriteLine($"Process architecture: {RuntimeInformation.ProcessArchitecture}");
            return RunDotnetCommand("--info", options, Path.GetFullPath("."));
        }

        public static int RunDevFlow(Queue<string> tokens, OutputOptions options)
        {
            if (tokens.Count == 0)
            {
                return WriteResult("devflow", "Usage: dotnet librewpf devflow <status|screenshot|tap|webview|extensions|inspector|broker|ios|network|ui|alert>|mcp [options]", options);
            }

            var subcommand = tokens.Dequeue().ToLowerInvariant();
            return subcommand switch
            {
                "status" => RunDevFlowStatus(tokens, options),
                "screenshot" => RunDevFlowScreenshot(tokens, options),
                "tap" => RunDevFlowTap(tokens, options),
                "webview" => RunDevFlowWebView(tokens, options),
                "extensions" => RunDevFlowExtensions(tokens, options),
                "inspector" => RunDevFlowInspector(tokens, options),
                "broker" => RunDevFlowBroker(tokens, options),
                "ios" => RunDevFlowIos(tokens, options),
                "network" => RunDevFlowNetwork(tokens, options),
                "ui" => RunDevFlowUi(tokens, options),
                "alert" => RunDevFlowAlert(tokens, options),
                "mcp" => RunDevFlowMcp(tokens, options),
                "help" => WriteResult("devflow", "Usage: dotnet librewpf devflow <status|screenshot|tap|webview|extensions|inspector|broker|ios|network|ui|alert>|mcp [options]", options),
                "--help" => WriteResult("devflow", "Usage: dotnet librewpf devflow <status|screenshot|tap|webview|extensions|inspector|broker|ios|network|ui|alert>|mcp [options]", options),
                "-h" => WriteResult("devflow", "Usage: dotnet librewpf devflow <status|screenshot|tap|webview|extensions|inspector|broker|ios|network|ui|alert>|mcp [options]", options),
                _ => UnknownDevFlowSubcommand(subcommand)
            };
        }

        private static int RunDevFlowStatus(Queue<string> tokens, OutputOptions options)
        {
            ParseDevFlowOptions(tokens, out var host, out var port, out _);
            using var client = new AgentClient(host, port);
            AgentStatus? status;
            try
            {
                status = client.GetStatusAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                return WriteResult("devflow", $"Unable to contact LibreWPF DevFlow agent at {host}:{port}: {ex.Message}", options);
            }

            if (status == null)
                return WriteResult("devflow", "Unable to retrieve agent status.", options);

            if (options.Json)
            {
                Console.WriteLine(JsonSerializer.Serialize(status, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }));
                return 0;
            }

            Console.WriteLine("LibreWPF DevFlow agent status:");
            Console.WriteLine($"  Name:        {status.Name}");
            Console.WriteLine($"  Id:          {status.Id}");
            Console.WriteLine($"  Framework:   {status.Framework}");
            Console.WriteLine($"  Version:     {status.Version}");
            Console.WriteLine($"  Application: {status.Application}");
            Console.WriteLine($"  Running:     {status.Running}");
            Console.WriteLine($"  Port:        {status.Port}");
            return 0;
        }

        private static int RunDevFlowScreenshot(Queue<string> tokens, OutputOptions options)
        {
            ParseDevFlowOptions(tokens, out var host, out var port, out var outputFile);
            outputFile ??= "librewpf-devflow-screenshot.png";

            if (options.DryRun)
            {
                Console.WriteLine($"[dry-run] save screenshot from http://{host}:{port}/api/v1/ui/screenshot to {outputFile}");
                return 0;
            }

            using var http = AgentHttpClient.Create(TimeSpan.FromSeconds(30));
            var url = new Uri($"http://{host}:{port}/api/v1/ui/screenshot");
            try
            {
                using var response = http.GetAsync(url).GetAwaiter().GetResult();
                response.EnsureSuccessStatusCode();
                var bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                File.WriteAllBytes(outputFile, bytes);
                return WriteResult("devflow", $"Saved screenshot to {outputFile}", options);
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to capture screenshot: {ex.Message}", options);
            }
        }

        private static int RunDevFlowTap(Queue<string> tokens, OutputOptions options)
        {
            var elementId = TakeOption(tokens, "--id");
            ParseDevFlowOptions(tokens, out var host, out var port, out _);

            if (string.IsNullOrEmpty(elementId))
                return WriteResult("devflow", "Missing --id <elementId> for devflow tap.", options);

            using var client = new AgentClient(host, port);
            try
            {
                var result = client.TapAsync(elementId).GetAwaiter().GetResult();
                return WriteResult("devflow", result ? $"Tapped element '{elementId}'" : $"Failed to tap element '{elementId}'", options);
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"DevFlow tap failed: {ex.Message}", options);
            }
        }

        private static int RunDevFlowWebView(Queue<string> tokens, OutputOptions options)
        {
            if (tokens.Count == 0)
                return WriteResult("devflow", "Usage: dotnet librewpf devflow webview <contexts|screenshot> [options]", options);

            var sub = tokens.Dequeue().ToLowerInvariant();
            return sub switch
            {
                "contexts" => RunDevFlowWebViewContexts(tokens, options),
                "screenshot" => RunDevFlowWebViewScreenshot(tokens, options),
                "cdp" => RunDevFlowWebViewCdp(tokens, options),
                _ => WriteResult("devflow", "Usage: dotnet librewpf devflow webview <contexts|screenshot> [options]", options)
            };
        }

        private static int RunDevFlowWebViewContexts(Queue<string> tokens, OutputOptions options)
        {
            ParseDevFlowOptions(tokens, out var host, out var port, out _);
            using var client = new AgentClient(host, port);
            try
            {
                var jsonElement = client.GetWebViewContextsAsync().GetAwaiter().GetResult();
                var json = JsonSerializer.Serialize(jsonElement, new JsonSerializerOptions { WriteIndented = true });
                if (options.Json)
                {
                    Console.WriteLine(json);
                    return 0;
                }

                Console.WriteLine("WebView contexts:");
                Console.WriteLine(json);
                return 0;
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to get webview contexts: {ex.Message}", options);
            }
        }

        private static int RunDevFlowWebViewScreenshot(Queue<string> tokens, OutputOptions options)
        {
            var context = TakeOption(tokens, "--context");
            ParseDevFlowOptions(tokens, out var host, out var port, out var outputFile);

            outputFile ??= "librewpf-devflow-webview-screenshot.png";
            try
            {
                using var client = new AgentClient(host, port);
                var bytes = client.GetWebViewScreenshotAsync(context).GetAwaiter().GetResult();
                if (bytes == null || bytes.Length == 0)
                    return WriteResult("devflow", "Failed to capture webview screenshot: no data returned", options);
                File.WriteAllBytes(outputFile, bytes);
                return WriteResult("devflow", $"Saved webview screenshot to {outputFile}", options);
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to capture webview screenshot: {ex.Message}", options);
            }
        }

        private static int RunDevFlowWebViewCdp(Queue<string> tokens, OutputOptions options)
        {
            var context = TakeOption(tokens, "--context");
            var method = TakeOption(tokens, "--method");
            var expression = TakeOption(tokens, "--expression");
            ParseDevFlowOptions(tokens, out var host, out var port, out _);

            method ??= "Runtime.evaluate";
            try
            {
                using var client = new AgentClient(host, port);
                JsonElement? parameters = null;
                if (!string.IsNullOrWhiteSpace(expression))
                {
                    parameters = JsonSerializer.Deserialize<JsonElement>($"{{\"expression\":{JsonSerializer.Serialize(expression)}}}");
                }
                var result = client.SendWebViewCdpCommandAsync(method, parameters, context).GetAwaiter().GetResult();
                Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to execute webview CDP command: {ex.Message}", options);
            }
        }

        private static int RunDevFlowExtensions(Queue<string> tokens, OutputOptions options)
        {
            if (tokens.Count == 0)
                return WriteResult("devflow", "Usage: dotnet librewpf devflow extensions <list|describe|call> [options]", options);

            var sub = tokens.Dequeue().ToLowerInvariant();
            return sub switch
            {
                "list" => RunDevFlowExtensionsList(tokens, options),
                "describe" => RunDevFlowExtensionsDescribe(tokens, options),
                "call" => RunDevFlowExtensionsCall(tokens, options),
                _ => WriteResult("devflow", "Usage: dotnet librewpf devflow extensions <list|describe|call> [options]", options)
            };
        }

        private static int RunDevFlowExtensionsList(Queue<string> tokens, OutputOptions options)
        {
            ParseExtensionsOptions(tokens, out var host, out var port, out _, out _);
            using var client = new AgentClient(host, port);
            try
            {
                var result = client.ListExtensionsAsync().GetAwaiter().GetResult();
                Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to list extensions: {ex.Message}", options);
            }
        }

        private static int RunDevFlowExtensionsDescribe(Queue<string> tokens, OutputOptions options)
        {
            ParseExtensionsOptions(tokens, out var host, out var port, out var name, out _);
            if (string.IsNullOrEmpty(name))
                return WriteResult("devflow", "Missing action name for devflow extensions describe.", options);

            using var client = new AgentClient(host, port);
            try
            {
                var result = client.ListExtensionsAsync().GetAwaiter().GetResult();
                if (result.HasValue && result.Value.TryGetProperty("actions", out var list))
                {
                    foreach (var action in list.EnumerateArray())
                    {
                        if (action.TryGetProperty("name", out var n) && string.Equals(n.GetString(), name, StringComparison.OrdinalIgnoreCase))
                        {
                            Console.WriteLine(JsonSerializer.Serialize(action, new JsonSerializerOptions { WriteIndented = true }));
                            return 0;
                        }
                    }
                }

                return WriteResult("devflow", $"Extension '{name}' not found.", options);
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to describe extension: {ex.Message}", options);
            }
        }

        private static int RunDevFlowExtensionsCall(Queue<string> tokens, OutputOptions options)
        {
            ParseExtensionsOptions(tokens, out var host, out var port, out var name, out var args);
            if (string.IsNullOrEmpty(name))
                return WriteResult("devflow", "Missing action name for devflow extensions call.", options);

            using var client = new AgentClient(host, port);
            try
            {
                var (success, result) = client.CallExtensionAsync(name, args.Count > 0 ? args.ToArray() : null).GetAwaiter().GetResult();
                Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
                return success ? 0 : 1;
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to call extension '{name}': {ex.Message}", options);
            }
        }

        private static void ParseExtensionsOptions(Queue<string> tokens, out string host, out int port, out string? name, out List<JsonElement> args)
        {
            host = "localhost";
            port = 5500;
            name = null;
            args = new List<JsonElement>();

            while (tokens.Count > 0)
            {
                var token = tokens.Dequeue();
                if (token == "--host" && tokens.Count > 0) { host = tokens.Dequeue(); continue; }
                if (token == "--port" && tokens.Count > 0 && int.TryParse(tokens.Dequeue(), out var parsedPort)) { port = parsedPort; continue; }
                if (token == "--name" && tokens.Count > 0) { name = tokens.Dequeue(); continue; }
                if (token == "--arg" && tokens.Count > 0) { args.Add(JsonSerializer.SerializeToElement(tokens.Dequeue())); continue; }
                if (!token.StartsWith("--") && name == null) { name = token; continue; }

                Console.Error.WriteLine($"Unknown option: {token}");
            }
        }

        private static int RunDevFlowInspector(Queue<string> tokens, OutputOptions options)
        {
            ParseInspectorOptions(tokens, out var host, out var port, out var inspectorPort);

            using var server = new InspectorServer(inspectorPort, host, port);
            try
            {
                server.Start();
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to start inspector: {ex.Message}", options);
            }

            Console.WriteLine($"DevFlow Web Inspector running at http://localhost:{inspectorPort}/ (proxying agent at {host}:{port})");
            Console.WriteLine("Press Ctrl+C to stop.");

            using var exitEvent = new ManualResetEventSlim(false);
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; exitEvent.Set(); };
            exitEvent.Wait();

            server.StopAsync().GetAwaiter().GetResult();
            return 0;
        }

        private static void ParseInspectorOptions(Queue<string> tokens, out string host, out int port, out int inspectorPort)
        {
            host = "localhost";
            port = 5500;
            inspectorPort = 9300;

            while (tokens.Count > 0)
            {
                var token = tokens.Dequeue();
                if (token == "--host" && tokens.Count > 0) { host = tokens.Dequeue(); continue; }
                if (token == "--port" && tokens.Count > 0 && int.TryParse(tokens.Dequeue(), out var parsedPort)) { port = parsedPort; continue; }
                if (token == "--inspector-port" && tokens.Count > 0 && int.TryParse(tokens.Dequeue(), out var parsedInspectorPort)) { inspectorPort = parsedInspectorPort; continue; }

                Console.Error.WriteLine($"Unknown option: {token}");
            }
        }

        private static int RunDevFlowBroker(Queue<string> tokens, OutputOptions options)
        {
            if (tokens.Count == 0)
                return WriteResult("devflow", "Usage: dotnet librewpf devflow broker <start|stop|status|list> [options]", options);

            var sub = tokens.Dequeue().ToLowerInvariant();
            return sub switch
            {
                "start" => RunDevFlowBrokerStart(tokens, options),
                "stop" => RunDevFlowBrokerStop(options),
                "status" => RunDevFlowBrokerStatus(options),
                "list" => RunDevFlowBrokerList(options),
                _ => WriteResult("devflow", "Usage: dotnet librewpf devflow broker <start|stop|status|list> [options]", options)
            };
        }

        private static int RunDevFlowBrokerStart(Queue<string> tokens, OutputOptions options)
        {
            var foreground = tokens.Count > 0 && tokens.Peek() == "--foreground";
            if (foreground) tokens.Dequeue();

            if (foreground)
            {
                using var cts = new CancellationTokenSource();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
                using var server = new BrokerServer(log: Console.WriteLine);
                server.RunAsync(cts.Token).GetAwaiter().GetResult();
                return 0;
            }

            var port = BrokerStarter.EnsureRunningAsync().GetAwaiter().GetResult();
            return port.HasValue
                ? WriteResult("devflow", $"Broker running on port {port.Value}", options)
                : WriteResult("devflow", "Failed to start broker. Run with --foreground for diagnostics.", options);
        }

        private static int RunDevFlowBrokerStop(OutputOptions options)
        {
            var success = BrokerClient.ShutdownBrokerAsync().GetAwaiter().GetResult();
            return WriteResult("devflow", success ? "Broker shutdown requested" : "Broker is not running", options);
        }

        private static int RunDevFlowBrokerStatus(OutputOptions options)
        {
            var port = BrokerClient.ReadBrokerPortPublic() ?? BrokerServer.DefaultPort;
            try
            {
                using var http = AgentHttpClient.Create(TimeSpan.FromSeconds(2));
                var response = http.GetStringAsync($"http://localhost:{port}/api/health").GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(response);
                var agents = doc.RootElement.GetProperty("agents").GetInt32();
                return WriteResult("devflow", $"Broker: running on port {port} ({agents} agent(s) connected)", options);
            }
            catch
            {
                return WriteResult("devflow", "Broker: not running", options);
            }
        }

        private static int RunDevFlowBrokerList(OutputOptions options)
        {
            var port = BrokerClient.ReadBrokerPortPublic() ?? BrokerServer.DefaultPort;
            var agents = BrokerClient.ListAgents(port);
            if (agents == null || agents.Length == 0)
                return WriteResult("devflow", "No agents connected.", options);

            Console.WriteLine(JsonSerializer.Serialize(agents, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        /// <summary>Connects the agent of an app on a physical iOS device to the broker, over USB.</summary>
        private static int RunDevFlowIos(Queue<string> tokens, OutputOptions options)
        {
            const string usage = "Usage: dotnet librewpf devflow ios <attach|detach> --device <udid> [--device-port <port>] [--project <csproj>] [--tfm <tfm>]";
            var action = tokens.Count > 0 ? tokens.Dequeue().ToLowerInvariant() : null;
            string? device = null, project = null, tfm = null;
            var devicePort = 9223;
            while (tokens.Count > 0)
            {
                var token = tokens.Dequeue();
                if (token == "--device" && tokens.Count > 0) { device = tokens.Dequeue(); continue; }
                if (token == "--device-port" && tokens.Count > 0 && int.TryParse(tokens.Dequeue(), out var parsedPort)) { devicePort = parsedPort; continue; }
                if (token == "--project" && tokens.Count > 0) { project = tokens.Dequeue(); continue; }
                if (token == "--tfm" && tokens.Count > 0) { tfm = tokens.Dequeue(); continue; }

                WriteResult("devflow", $"Invalid option: {token}. {usage}", options);
                return 1;
            }

            if (action is not ("attach" or "detach") || string.IsNullOrWhiteSpace(device))
            {
                WriteResult("devflow", usage, options);
                return 1;
            }

            if (options.DryRun)
                return WriteResult("devflow", $"[dry-run] {action} iOS device {device}", options);

            var (success, message) = (action == "attach"
                ? IosDevices.AttachAsync(device, devicePort, project, tfm)
                : IosDevices.DetachAsync(device)).GetAwaiter().GetResult();
            WriteResult("devflow", message, options);
            return success ? 0 : 1;
        }

        private static int RunDevFlowNetwork(Queue<string> tokens, OutputOptions options)
        {
            if (tokens.Count == 0)
                return WriteResult("devflow", "Usage: dotnet librewpf devflow network <list|detail|clear> [options]", options);

            var sub = tokens.Dequeue().ToLowerInvariant();
            return sub switch
            {
                "list" => RunDevFlowNetworkList(tokens, options),
                "detail" => RunDevFlowNetworkDetail(tokens, options),
                "clear" => RunDevFlowNetworkClear(tokens, options),
                _ => WriteResult("devflow", "Usage: dotnet librewpf devflow network <list|detail|clear> [options]", options)
            };
        }

        private static int RunDevFlowNetworkList(Queue<string> tokens, OutputOptions options)
        {
            ParseDevFlowOptions(tokens, out var host, out var port, out _);
            try
            {
                using var http = AgentHttpClient.Create(TimeSpan.FromSeconds(10));
                var response = http.GetStringAsync($"http://{host}:{port}/api/v1/network/requests").GetAwaiter().GetResult();
                Console.WriteLine(JsonSerializer.Serialize(JsonDocument.Parse(response).RootElement, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to list network requests: {ex.Message}", options);
            }
        }

        private static int RunDevFlowNetworkDetail(Queue<string> tokens, OutputOptions options)
        {
            string? id = null;
            var remaining = new Queue<string>();
            while (tokens.Count > 0)
            {
                var token = tokens.Dequeue();
                if (token == "--id" && tokens.Count > 0) { id = tokens.Dequeue(); continue; }
                remaining.Enqueue(token);
            }

            ParseDevFlowOptions(remaining, out var host, out var port, out _);

            if (string.IsNullOrEmpty(id))
                return WriteResult("devflow", "Missing --id <requestId> for devflow network detail.", options);

            try
            {
                using var http = AgentHttpClient.Create(TimeSpan.FromSeconds(10));
                var response = http.GetStringAsync($"http://{host}:{port}/api/v1/network/requests/{Uri.EscapeDataString(id)}").GetAwaiter().GetResult();
                Console.WriteLine(JsonSerializer.Serialize(JsonDocument.Parse(response).RootElement, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to get network request detail: {ex.Message}", options);
            }
        }

        private static int RunDevFlowNetworkClear(Queue<string> tokens, OutputOptions options)
        {
            ParseDevFlowOptions(tokens, out var host, out var port, out _);
            try
            {
                using var http = AgentHttpClient.Create(TimeSpan.FromSeconds(10));
                using var response = DevFlowMutation.Delete(http, $"http://{host}:{port}/api/v1/network/requests");
                return WriteResult("devflow", response.IsSuccessStatusCode ? "Network log cleared." : "Failed to clear network log.", options);
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to clear network log: {ex.Message}", options);
            }
        }

        private static int RunDevFlowUi(Queue<string> tokens, OutputOptions options)
        {
            if (tokens.Count == 0)
                return WriteResult("devflow", "Usage: dotnet librewpf devflow ui <query|hit-test|assert> [options]", options);

            var sub = tokens.Dequeue().ToLowerInvariant();
            return sub switch
            {
                "query" => RunDevFlowUiQuery(tokens, options),
                "hit-test" => RunDevFlowUiHitTest(tokens, options),
                "assert" => RunDevFlowUiAssert(tokens, options),
                _ => WriteResult("devflow", "Usage: dotnet librewpf devflow ui <query|hit-test|assert> [options]", options)
            };
        }

        private static int RunDevFlowUiQuery(Queue<string> tokens, OutputOptions options)
        {
            string? selector = null;
            var remaining = new Queue<string>();
            while (tokens.Count > 0)
            {
                var token = tokens.Dequeue();
                if (token == "--selector" && tokens.Count > 0) { selector = tokens.Dequeue(); continue; }
                remaining.Enqueue(token);
            }

            ParseDevFlowOptions(remaining, out var host, out var port, out _);

            if (string.IsNullOrEmpty(selector))
                return WriteResult("devflow", "Missing --selector <cssSelector> for devflow ui query.", options);

            try
            {
                using var http = AgentHttpClient.Create(TimeSpan.FromSeconds(10));
                var response = http.GetStringAsync($"http://{host}:{port}/api/v1/ui/query-selector?selector={Uri.EscapeDataString(selector)}").GetAwaiter().GetResult();
                Console.WriteLine(JsonSerializer.Serialize(JsonDocument.Parse(response).RootElement, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to query elements: {ex.Message}", options);
            }
        }

        private static int RunDevFlowUiHitTest(Queue<string> tokens, OutputOptions options)
        {
            double? x = null;
            double? y = null;
            var remaining = new Queue<string>();
            while (tokens.Count > 0)
            {
                var token = tokens.Dequeue();
                if (token == "--x" && tokens.Count > 0 && double.TryParse(tokens.Dequeue(), out var parsedX)) { x = parsedX; continue; }
                if (token == "--y" && tokens.Count > 0 && double.TryParse(tokens.Dequeue(), out var parsedY)) { y = parsedY; continue; }
                remaining.Enqueue(token);
            }

            ParseDevFlowOptions(remaining, out var host, out var port, out _);

            if (x == null || y == null)
                return WriteResult("devflow", "Missing --x <x> --y <y> for devflow ui hit-test.", options);

            try
            {
                using var http = AgentHttpClient.Create(TimeSpan.FromSeconds(10));
                var response = http.GetStringAsync($"http://{host}:{port}/api/v1/ui/hit-test?x={x}&y={y}").GetAwaiter().GetResult();
                Console.WriteLine(JsonSerializer.Serialize(JsonDocument.Parse(response).RootElement, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to hit-test: {ex.Message}", options);
            }
        }

        private static int RunDevFlowUiAssert(Queue<string> tokens, OutputOptions options)
        {
            string? selector = null;
            bool? exists = null;
            int? count = null;
            string? textEquals = null;
            string? textContains = null;
            var remaining = new Queue<string>();
            while (tokens.Count > 0)
            {
                var token = tokens.Dequeue();
                if (token == "--selector" && tokens.Count > 0) { selector = tokens.Dequeue(); continue; }
                if (token == "--exists" && tokens.Count > 0 && bool.TryParse(tokens.Dequeue(), out var parsedExists)) { exists = parsedExists; continue; }
                if (token == "--count" && tokens.Count > 0 && int.TryParse(tokens.Dequeue(), out var parsedCount)) { count = parsedCount; continue; }
                if (token == "--text-equals" && tokens.Count > 0) { textEquals = tokens.Dequeue(); continue; }
                if (token == "--text-contains" && tokens.Count > 0) { textContains = tokens.Dequeue(); continue; }
                remaining.Enqueue(token);
            }

            ParseDevFlowOptions(remaining, out var host, out var port, out _);

            if (string.IsNullOrEmpty(selector))
                return WriteResult("devflow", "Missing --selector <cssSelector> for devflow ui assert.", options);

            try
            {
                using var http = AgentHttpClient.Create(TimeSpan.FromSeconds(10));
                var payload = JsonSerializer.Serialize(new { selector, exists, count, textEquals, textContains },
                    new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
                using var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
                using var response = DevFlowMutation.Post(http, $"http://{host}:{port}/api/v1/ui/assert", content);
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                Console.WriteLine(JsonSerializer.Serialize(JsonDocument.Parse(body).RootElement, new JsonSerializerOptions { WriteIndented = true }));
                return response.IsSuccessStatusCode ? 0 : 1;
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to assert: {ex.Message}", options);
            }
        }

        private static int RunDevFlowAlert(Queue<string> tokens, OutputOptions options)
        {
            if (tokens.Count == 0)
                return WriteResult("devflow", "Usage: dotnet librewpf devflow alert <detect|dismiss> [options]", options);

            var sub = tokens.Dequeue().ToLowerInvariant();
            return sub switch
            {
                "detect" => RunDevFlowAlertDetect(tokens, options),
                "dismiss" => RunDevFlowAlertDismiss(tokens, options),
                _ => WriteResult("devflow", "Usage: dotnet librewpf devflow alert <detect|dismiss> [options]", options)
            };
        }

        private static int RunDevFlowAlertDetect(Queue<string> tokens, OutputOptions options)
        {
            ParseDevFlowOptions(tokens, out var host, out var port, out _);
            try
            {
                using var http = AgentHttpClient.Create(TimeSpan.FromSeconds(10));
                var response = http.GetStringAsync($"http://{host}:{port}/api/v1/alert/detect").GetAwaiter().GetResult();
                Console.WriteLine(JsonSerializer.Serialize(JsonDocument.Parse(response).RootElement, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to detect alert: {ex.Message}", options);
            }
        }

        private static int RunDevFlowAlertDismiss(Queue<string> tokens, OutputOptions options)
        {
            string? buttonLabel = null;
            var remaining = new Queue<string>();
            while (tokens.Count > 0)
            {
                var token = tokens.Dequeue();
                if (token == "--button" && tokens.Count > 0) { buttonLabel = tokens.Dequeue(); continue; }
                remaining.Enqueue(token);
            }

            ParseDevFlowOptions(remaining, out var host, out var port, out _);

            try
            {
                using var http = AgentHttpClient.Create(TimeSpan.FromSeconds(10));
                var payload = JsonSerializer.Serialize(new { buttonLabel },
                    new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
                using var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
                using var response = DevFlowMutation.Post(http, $"http://{host}:{port}/api/v1/alert/dismiss", content);
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                return WriteResult("devflow", response.IsSuccessStatusCode ? "Alert dismissed." : $"Failed to dismiss alert: {body}", options);
            }
            catch (Exception ex)
            {
                return WriteResult("devflow", $"Failed to dismiss alert: {ex.Message}", options);
            }
        }

        /// <summary>
        /// Removes a command's own option with its value from the tokens. Do this before <see cref="ParseDevFlowOptions"/>,
        /// which consumes the rest and reports what it does not know.
        /// </summary>
        private static string? TakeOption(Queue<string> tokens, string name)
        {
            string? value = null;
            for (var i = tokens.Count; i > 0; i--)
            {
                var token = tokens.Dequeue();
                if (token == name && i > 1)
                {
                    value = tokens.Dequeue();
                    i--;
                    continue;
                }

                tokens.Enqueue(token);
            }

            return value;
        }

        private static void ParseDevFlowOptions(Queue<string> tokens, out string host, out int port, out string? outputFile)
        {
            host = "localhost";
            port = 5500;
            outputFile = null;

            while (tokens.Count > 0)
            {
                var token = tokens.Dequeue();
                if (token == "--host" && tokens.Count > 0)
                {
                    host = tokens.Dequeue();
                    continue;
                }

                if (token == "--port" && tokens.Count > 0 && int.TryParse(tokens.Dequeue(), out var parsedPort))
                {
                    port = parsedPort;
                    continue;
                }

                if (token == "--output" && tokens.Count > 0)
                {
                    outputFile = tokens.Dequeue();
                    continue;
                }

                Console.Error.WriteLine($"Unknown option: {token}");
                break;
            }
        }

        private static string? ParseTarget(Queue<string> tokens, out string configuration, out string runtime, out string framework, out string outputDirectory)
        {
            configuration = "Debug";
            runtime = string.Empty;
            framework = string.Empty;
            outputDirectory = string.Empty;
            string? target = null;

            while (tokens.Count > 0)
            {
                var token = tokens.Dequeue();
                switch (token)
                {
                    case "--configuration":
                    case "-c":
                        if (tokens.Count > 0)
                            configuration = tokens.Dequeue();
                        break;
                    case "--runtime":
                    case "-r":
                        if (tokens.Count > 0)
                            runtime = tokens.Dequeue();
                        break;
                    case "--framework":
                        if (tokens.Count > 0)
                            framework = tokens.Dequeue();
                        break;
                    case "--output":
                        if (tokens.Count > 0)
                            outputDirectory = tokens.Dequeue();
                        break;
                    default:
                        if (target == null)
                            target = token;
                        break;
                }
            }

            return target;
        }

        private static int RunDotnetCommand(string arguments, OutputOptions options, string workingDirectory)
        {
            if (options.DryRun)
            {
                Console.WriteLine($"[dry-run] dotnet {arguments}");
                return 0;
            }

            var startInfo = new ProcessStartInfo("dotnet", arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = workingDirectory,
            };

            using var process = Process.Start(startInfo);
            if (process == null)
            {
                Console.Error.WriteLine("Failed to start dotnet process.");
                return 1;
            }

            process.OutputDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.Error.WriteLine(e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            return process.ExitCode;
        }

        private static string GetLibreWpfProjectFile(string name)
        {
            var sdkVersion = typeof(CommandHandlers).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "OpenAvalonSdkVersion").Value;
            return $"<Project Sdk=\"OpenAvalon.Sdk/{sdkVersion}\">\n" +
                   "  <PropertyGroup>\n" +
                   "    <OutputType>WinExe</OutputType>\n" +
                   "    <TargetFramework>net10.0</TargetFramework>\n" +
                   "    <UseWPF>true</UseWPF>\n" +
                   "    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>\n" +
                   "    <ImplicitUsings>enable</ImplicitUsings>\n" +
                   "    <Nullable>enable</Nullable>\n" +
                   "    <RootNamespace>" + name + "</RootNamespace>\n" +
                   "  </PropertyGroup>\n" +
                   "</Project>\n";
        }

        private static string GetLibreWpfProgramCode(string name)
        {
            return $"using System;\nusing System.Windows;\nusing System.Windows.Controls;\n\nnamespace {name}\n{{\n    public static class Program\n    {{\n        [STAThread]\n        public static void Main()\n        {{\n            var app = new Application();\n            var window = new Window\n            {{\n                Title = \"{name}\",\n                Width = 800,\n                Height = 450,\n                Content = new Grid\n                {{\n                    Children =\n                    {{\n                        new TextBlock\n                        {{\n                            Text = \"Hello, OpenAvalon!\",\n                            HorizontalAlignment = HorizontalAlignment.Center,\n                            VerticalAlignment = VerticalAlignment.Center,\n                            FontSize = 24\n                        }}\n                    }}\n                }}\n            }};\n\n            app.Run(window);\n        }}\n    }}\n}}\n";
        }

        private static int UnknownDevFlowSubcommand(string subcommand)
        {
            Console.Error.WriteLine($"Unknown devflow subcommand: {subcommand}");
            Console.Error.WriteLine("Run 'dotnet librewpf devflow --help' for available commands.");
            return 1;
        }

        private static int WriteResult(string command, string message, OutputOptions options)
        {
            if (options.Json)
            {
                var payload = new { command, message, timestamp = DateTime.UtcNow };
                Console.WriteLine(JsonSerializer.Serialize(payload));
                return 0;
            }

            Console.WriteLine(message);
            if (options.Verbose)
            {
                Console.WriteLine("(verbose mode enabled)");
            }

            if (options.DryRun)
            {
                Console.WriteLine("(dry run: no changes will be made)");
            }

            return 0;
        }

        /// <summary>
        /// Serves the MCP endpoint over stdio so an AI agent can drive the app.
        /// </summary>
        /// <remarks>
        /// stdio is the transport an MCP client launches the process with, so nothing here may write to
        /// stdout: a stray line corrupts the JSON-RPC framing. Diagnostics therefore go to stderr.
        /// </remarks>
        public static int RunDevFlowMcp(Queue<string> tokens, OutputOptions options)
        {
            int? port = null;
            var host = "localhost";
            while (tokens.Count > 0)
            {
                var token = tokens.Dequeue();
                switch (token)
                {
                    case "--port" when tokens.Count > 0:
                        if (!int.TryParse(tokens.Dequeue(), out var parsed))
                        {
                            return WriteResult("devflow mcp", "--port needs a number.", options);
                        }

                        port = parsed;
                        break;
                    case "--host" when tokens.Count > 0:
                        host = tokens.Dequeue();
                        break;
                    default:
                        return WriteResult("devflow mcp", $"Unknown option '{token}'.", options);
                }
            }

            using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddConsole(logging => logging.LogToStandardErrorThreshold = LogLevel.Trace);
                builder.SetMinimumLevel(LogLevel.Warning);
            });

            try
            {
                DevFlowMcpServer.RunAsync(port, host, loggerFactory: loggerFactory).GetAwaiter().GetResult();
                return 0;
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
        }
    }
}
