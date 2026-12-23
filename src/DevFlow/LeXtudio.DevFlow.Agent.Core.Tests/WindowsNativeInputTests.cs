using System;
using System.Runtime.InteropServices;
using Xunit;

namespace LeXtudio.DevFlow.Agent.Core.Tests;

public class WindowsNativeInputTests
{
    /// <summary>SendInput refuses the call when the size it gets is not that of the INPUT structure of Windows.</summary>
    [Fact]
    public void InputHasTheSizeWindowsExpects()
        => Assert.Equal(IntPtr.Size == 8 ? 40 : 28, Marshal.SizeOf<WindowsNativeInput.INPUT>());
}
