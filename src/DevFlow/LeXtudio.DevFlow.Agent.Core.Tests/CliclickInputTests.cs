using LeXtudio.DevFlow.Agent.Core;
using Xunit;

namespace LeXtudio.DevFlow.Agent.Core.Tests;

public class CliclickInputTests
{
    [Fact]
    public void Only_the_tool_beside_the_application_is_used()
    {
        string root = Directory.CreateTempSubdirectory("devflow-click").FullName;
        string? path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            string app = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
            string installed = Directory.CreateDirectory(Path.Combine(root, "installed")).FullName;
            File.WriteAllText(Path.Combine(installed, "cliclick"), "");
            Environment.SetEnvironmentVariable("PATH", installed + Path.PathSeparator + path);

            Assert.Null(CliclickInput.ResolvePath(app));

            string name = OperatingSystem.IsWindows() ? "CliclickSharp.exe" : "CliclickSharp";
            string bundled = Path.Combine(app, name);
            File.WriteAllText(bundled, "");
            Assert.Equal(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows() ? bundled : null, CliclickInput.ResolvePath(app));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            Directory.Delete(root, recursive: true);
        }
    }
}
