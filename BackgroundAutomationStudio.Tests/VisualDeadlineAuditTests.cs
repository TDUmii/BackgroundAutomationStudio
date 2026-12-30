using System.Diagnostics;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

[Collection("Input and capture timing")]
public sealed class VisualDeadlineAuditTests
{
    private static readonly VisualMatchResult Found = new(true, 17, 9, 1, 8, 8);
    private static Task Ready(CancellationToken _) => Task.CompletedTask;

    [Fact]
    public async Task StopInFinalReadinessCheckCannotAuthorizeAClick()
    {
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BackgroundAutomationRunner.WaitForMatchAsync(
            0, 100, false, "missed", _ => Found, () => { stop.Cancel(); return true; }, Ready, stop.Token));
    }

    [Fact]
    public async Task DeadlineDuringFinalReadinessCheckCannotAuthorizeAClick()
    {
        var scanToken = CancellationToken.None;
        await Assert.ThrowsAsync<TimeoutException>(() => BackgroundAutomationRunner.WaitForMatchAsync(
            300, 100, false, "missed", token => { scanToken = token; return Found; },
            () => scanToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(4)), Ready, CancellationToken.None));
    }

    [Fact]
    public async Task MeasuredPollingDelayExcludesTimeWaitingForTheTarget()
    {
        var paused = TimeSpan.Zero;
        var started = Stopwatch.GetTimestamp();
        var active = await BackgroundAutomationRunner.DelayWithPauseAsync(15, async token =>
        {
            var begin = Stopwatch.GetTimestamp();
            await Task.Delay(25, token);
            paused += Stopwatch.GetElapsedTime(begin);
        }, CancellationToken.None);
        Assert.True(active >= TimeSpan.FromMilliseconds(15));
        Assert.True(Stopwatch.GetElapsedTime(started) >= active + paused);
    }
}
