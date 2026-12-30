using BackgroundAutomationStudio.Native;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.Tests;

public sealed class RecorderDwellTests
{
    [Fact]
    public void StaleCursorPollNeverCreatesAnExtraMovementAtACorner()
    {
        var start = new POINT(10, 20);
        var corner = new POINT(10, 90);
        var path = new RecorderDragPath(start);
        Assert.True(path.Sample(200, corner, true));
        Assert.False(path.CanSampleDwell(206, start));
        Assert.False(path.CanSampleDwell(210, corner));
        Assert.False(path.CanSampleDwell(450, start));
        Assert.False(path.CanSampleDwell(450, new POINT(11, 90)));
        for (var ms = 240; ms <= 720; ms += 20)
        {
            Assert.True(path.CanSampleDwell(ms, corner));
            Assert.True(path.Sample(ms, corner, true));
            Assert.False(path.CanSampleDwell(ms, corner));
        }
        Assert.True(path.Finish(950, new POINT(100, 90), out var points));
        Assert.Equal([new DragWaypoint(200, 10, 90), new DragWaypoint(720, 10, 90)], points);
        Assert.False(path.MergedTimes);
    }

    [Fact]
    public void MovementResetsTheQuietPeriodEvenAfterATimerConfirmedTheLastPoint()
    {
        var path = new RecorderDragPath(new POINT(10, 20));
        var stationary = new POINT(15, 25);
        var moving = new POINT(16, 26);
        Assert.True(path.Sample(50, stationary, true));
        Assert.True(path.CanSampleDwell(300, stationary));
        Assert.True(path.Sample(300, stationary, true));
        Assert.True(path.Sample(301, moving, true));
        Assert.False(path.CanSampleDwell(325, moving));
        Assert.False(path.CanSampleDwell(410, stationary));
        Assert.True(path.CanSampleDwell(410, moving));
    }
}
