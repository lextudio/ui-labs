using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Xunit;

namespace LeXtudio.DevFlow.Agent.Core.Tests;

public class WindowsNativeInputTests
{
    /// <summary>SendInput refuses the call when the size it gets is not that of the INPUT structure of Windows.</summary>
    [Fact]
    public void InputHasTheSizeWindowsExpects()
        => Assert.Equal(IntPtr.Size == 8 ? 40 : 28, Marshal.SizeOf<WindowsNativeInput.INPUT>());

    private class TextBase { }
    private sealed class NumberEditor : TextBase { }
    private sealed class MultiLineTextBox { }
    private sealed class PasswordBox { }
    private sealed class Label { }
    private sealed class TextBlock { }

    [Fact]
    public void OnlyEditorsTakeText()
    {
        Assert.True(WindowsNativeActions.TakesText(new NumberEditor()));
        Assert.True(WindowsNativeActions.TakesText(new MultiLineTextBox()));
        Assert.True(WindowsNativeActions.TakesText(new PasswordBox()));
        Assert.False(WindowsNativeActions.TakesText(new Label()));
        Assert.False(WindowsNativeActions.TakesText(new TextBlock()));
        Assert.False(WindowsNativeActions.TakesText(null));
    }

    [Fact]
    public async Task AnswersOfOtherActionsAreNotDelayed()
    {
        var answer = new ActionSimulationResult { SimulationMode = SimulationModes.PropertyMutation };
        Assert.Same(answer, await WindowsNativeActions.WhenHandledAsync(Task.FromResult<object?>(answer), _ => throw new InvalidOperationException()));
    }
}
