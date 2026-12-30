using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class NativeBindingTests
{
    [Theory]
    [InlineData(0, 12, 34)]
    [InlineData(51, 0, 34)]
    [InlineData(51, 12, 0)]
    [InlineData(52, 12, 34)]
    [InlineData(51, 13, 34)]
    [InlineData(51, 12, 35)]
    public void AnyChangedIdentifierAbortsBeforeRecordingOrRunning(int actual, uint pid, uint thread)
    {
        var selected = new WindowTarget { LastKnownHwnd = 51, ProcessId = 12, WindowThreadId = 34 };
        Assert.Throws<InvalidOperationException>(() => WindowManager.RequireBinding(selected, new IntPtr(actual), pid, thread));
        WindowManager.RequireBinding(selected, new IntPtr(51), 12, 34);
    }

    [Fact]
    public void AReferenceSizeWithoutNativeIdentityStillWorksForRecording()
    {
        var reference = new WindowTarget { ReferenceClientWidth = 1280, ReferenceClientHeight = 720 };
        WindowManager.RequireBinding(reference, new IntPtr(51), 12, 34);
    }
}
