using System;
using System.IO;
using Xunit;

namespace LeXtudio.LibreWpf.Cli.UnitTests;

public class CliEntryTests
{
    [Theory]
    [InlineData("devflow", "tap", "--port", "1", "--id", "x")]
    [InlineData("devflow", "tap", "--id", "x", "--port", "1")]
    [InlineData("devflow", "webview", "cdp", "--port", "1", "--method", "m", "--expression", "e", "--context", "c")]
    [InlineData("devflow", "webview", "screenshot", "--port", "1", "--context", "c")]
    public void DevFlowOptions_WorkInAnyOrder(params string[] args)
    {
        var (stdout, stderr) = (Console.Out, Console.Error);
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(output);
            Program.Main(args);
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }

        // Nothing listens on port 1: failing to connect is as far as a command with accepted options gets.
        Assert.DoesNotContain("Unknown option", output.ToString());
        Assert.DoesNotContain("Missing", output.ToString());
        Assert.Contains("ailed", output.ToString());
    }

    [Fact]
    public void Main_NoArgs_ReturnsZero()
    {
        var exitCode = Program.Main(Array.Empty<string>());
        Assert.Equal(0, exitCode);
    }

    [Fact]
    public void Main_HelpArg_ReturnsZero()
    {
        var exitCode = Program.Main(new[] { "--help" });
        Assert.Equal(0, exitCode);
    }

    [Fact]
    public void Main_UnknownCommand_ReturnsOne()
    {
        var exitCode = Program.Main(new[] { "unknown-command" });
        Assert.Equal(1, exitCode);
    }

    [Fact]
    public void Main_VersionCommand_ReturnsZero()
    {
        var exitCode = Program.Main(new[] { "version" });
        Assert.Equal(0, exitCode);
    }

    [Fact]
    public void Main_DoctorCommand_ReturnsZero()
    {
        var exitCode = Program.Main(new[] { "doctor" });
        Assert.Equal(0, exitCode);
    }

    [Theory]
    [InlineData("attach")]
    [InlineData("detach")]
    public void DevFlowIos_WithoutDevice_ReturnsOne(string action)
    {
        Assert.Equal(1, Program.Main(new[] { "devflow", "ios", action }));
    }

    [Fact]
    public void DevFlowIos_DryRun_ReturnsZero()
    {
        Assert.Equal(0, Program.Main(new[] { "--dry-run", "devflow", "ios", "attach", "--device", "UDID", "--device-port", "9355" }));
    }

    [Fact]
    public void RunNew_CreatesProjectFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var originalDir = Environment.CurrentDirectory;
            Environment.CurrentDirectory = tempDir;
            try
            {
                var exitCode = Program.Main(new[] { "new", "TestLibreWpfApp" });
                Assert.Equal(0, exitCode);
                Assert.True(File.Exists(Path.Combine(tempDir, "TestLibreWpfApp", "TestLibreWpfApp.csproj")));
                Assert.True(File.Exists(Path.Combine(tempDir, "TestLibreWpfApp", "Program.cs")));

                var csproj = File.ReadAllText(Path.Combine(tempDir, "TestLibreWpfApp", "TestLibreWpfApp.csproj"));
                Assert.Matches("<Project Sdk=\"OpenAvalon\\.Sdk/[0-9]+\\.[0-9]+\\.[0-9]+(-[0-9A-Za-z.]+)?\">", csproj);
            }
            finally
            {
                Environment.CurrentDirectory = originalDir;
            }
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void Main_JsonFlag_EmitsJson()
    {
        var output = new StringWriter();
        var originalOut = Console.Out;
        Console.SetOut(output);
        try
        {
            var exitCode = Program.Main(new[] { "--json", "version" });
            Assert.Equal(0, exitCode);
            var result = output.ToString();
            Assert.Contains("\"command\"", result);
            Assert.Contains("\"message\"", result);
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public void Main_DryRun_DoesNotCreateFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var originalDir = Environment.CurrentDirectory;
            Environment.CurrentDirectory = tempDir;
            try
            {
                var exitCode = Program.Main(new[] { "--dry-run", "new", "DryRunApp" });
                Assert.Equal(0, exitCode);
                Assert.False(Directory.Exists(Path.Combine(tempDir, "DryRunApp")));
            }
            finally
            {
                Environment.CurrentDirectory = originalDir;
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }
}
