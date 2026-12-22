using System;
using System.IO;
using Xunit;

namespace LeXtudio.Jalium.Cli.UnitTests
{
    public class CliEntryTests
    {
        [Theory]
        [InlineData("devflow", "tap", "--port", "1", "--id", "x")]
        [InlineData("devflow", "tap", "--id", "x", "--port", "1")]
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
        public void NoArguments_ShowsHelp()
        {
            var output = CaptureConsole(() => Program.Main(Array.Empty<string>()));
            Assert.Contains("LeXtudio.Jalium.Cli - Jalium command line utility", output);
        }

        [Fact]
        public void DoctorCommand_PrintsDoctorMessage()
        {
            var output = CaptureConsole(() => Program.Main(new[] { "doctor" }));
            Assert.Contains("Validated the Jalium development environment.", output);
        }

        private static string CaptureConsole(Func<int> action)
        {
            var stdout = Console.Out;
            try
            {
                using var writer = new StringWriter();
                Console.SetOut(writer);
                action();
                return writer.ToString();
            }
            finally
            {
                Console.SetOut(stdout);
            }
        }
    }
}
