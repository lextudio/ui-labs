using LeXtudio.DevFlow.Agent.Wpf;
using Xunit;

namespace LeXtudio.DevFlow.Agent.Core.Tests;

/// <summary>
/// The crop maths behind element screenshots on macOS. The measured case is the OpenDevelop start-page button:
/// a 1024x768 pt window captured at 2x (2048x1536 px) with a 28 pt title bar over a 740 pt content area, button
/// at (312, 346) in content coordinates, 73x18 pt, which must land at (624, 748) and be 146x36 px.
/// </summary>
public class CropGeometryTests
{
    [Fact]
    public void TitleBarIsWindowMinusClientArea()
    {
        Assert.Equal(28, CropGeometry.TitleBarHeight(768, 740));
    }

    [Theory]
    [InlineData(768, 0)]
    [InlineData(768, -1)]
    [InlineData(700, 740)]
    public void TitleBarIsZeroWhenClientAreaIsUnknownOrLarger(double window, double client)
    {
        Assert.Equal(0, CropGeometry.TitleBarHeight(window, client));
    }

    [Fact]
    public void MeasuredButtonLandsOnItsRetinaPixels()
    {
        var titleBar = CropGeometry.TitleBarHeight(768, 740);

        var r = CropGeometry.ToPixels((312, 346 + titleBar, 73, 18), (1024, 768), 2048, 1536);

        Assert.Equal((624d, 748d, 146d, 36d), r);
    }

    // The New Project dialog of OpenDevelop: 780x680 pt with a 652 pt client area, captured at 2x (1560x1360 px). Its
    // content has a margin of 12, so the content itself is only 628 pt high.
    [Fact]
    public void WindowItselfIsTheCompleteCapture()
    {
        Assert.Null(CropGeometry.CaptureRegion(true, (0, 0), (780, 680), 680, 652));
    }

    [Theory]
    [InlineData(0, 0, 780, 652, 0, 56, 1560, 1304)] // the template root fills the client area
    [InlineData(12, 12, 756, 628, 24, 80, 1512, 1256)] // the content, inside its margin
    [InlineData(117, 12, 651, 24, 234, 80, 1302, 48)] // a control on the first row
    public void DialogElementsAreOffsetByTheTitleBarOnly(double x, double y, double w, double h,
        double px, double py, double pw, double ph)
    {
        var region = CropGeometry.CaptureRegion(false, (x, y), (w, h), 680, 652);

        Assert.NotNull(region);
        Assert.Equal((px, py, pw, ph), CropGeometry.ToPixels(region.Value, (780, 680), 1560, 1360));
    }

    [Fact]
    public void WindowWithoutATitleBarDoesNotOffsetItsElements()
    {
        Assert.Equal((5d, 6d, 70d, 80d), CropGeometry.CaptureRegion(false, (5, 6), (70, 80), 300, 300));
    }

    [Fact]
    public void ScaleFollowsTheImageNotAFixedFactor()
    {
        var r = CropGeometry.ToPixels((10, 10, 20, 20), (100, 100), 100, 100);

        Assert.Equal((10d, 10d, 20d, 20d), r);
    }

    [Fact]
    public void RegionPartlyOutsideTheImageIsClamped()
    {
        var r = CropGeometry.ToPixels((-10, 90, 30, 30), (100, 100), 200, 200);

        Assert.Equal((0d, 180d, 40d, 20d), r);
    }

    [Theory]
    [InlineData(200, 200, 10, 10)]
    [InlineData(-50, 0, 10, 10)]
    [InlineData(0, 0, 0, 10)]
    [InlineData(0, 0, 10, 0)]
    public void EmptyOrFullyOutsideRegionGivesNull(double x, double y, double w, double h)
    {
        Assert.Null(CropGeometry.ToPixels((x, y, w, h), (100, 100), 100, 100));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    public void UnknownWindowSizeGivesNull(double w, double h)
    {
        Assert.Null(CropGeometry.ToPixels((0, 0, 10, 10), (w, h), 100, 100));
    }
}
