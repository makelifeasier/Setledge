using Xunit;

namespace Setledge.Tests;

public sealed class PlacementTests
{
    [Theory]
    [InlineData(96)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(168)]
    [InlineData(192)]
    public void UnpluggingFloatingDisplayUsesItsSavedPlacementAndReconnectingRestoresIt(int dpi)
    {
        var originalArea = new Rectangle(-2560, -120, 2560, 1440);
        var original = new Rectangle(-2410, 30, 600, 660);
        var settings = new ShelfSettings { Floating = true, FloatingMonitor = "external" };
        settings.FloatingWindows["external"] = ShelfPlacement.Remember(original, originalArea, 144);
        settings.DockedWindows["internal"] = new WindowGeometry(0, 0, 480, 500);
        var replacement = new Rectangle(80, 60, 1920, 1080);
        var result = ShelfPlacement.Resolve(settings, "internal", replacement, dpi, new Size(430, 580));
        int Scale(int value) => (int)Math.Round(value * dpi / 96d);
        Assert.Equal(new Rectangle(80 + Scale(100), 60 + Scale(100), Scale(400), Scale(440)), result);
        Assert.Single(settings.FloatingWindows);
        Assert.Equal(original, ShelfPlacement.Resolve(settings, "external", originalArea, 144, Size.Empty));
    }

    [Theory]
    [InlineData("Left", 96)]
    [InlineData("Right", 144)]
    [InlineData("Right", 192)]
    public void DockAndRailRemainTogetherAfterWorkingAreaShrinks(string edge, int dpi)
    {
        var settings = new ShelfSettings { DockEdge = edge, DockMonitor = "gone" };
        settings.DockedWindows["gone"] = new WindowGeometry(100, 1100, 410, 510);
        var area = new Rectangle(-1366, -768, 1366, 720);
        var bounds = ShelfPlacement.Resolve(settings, "laptop", area, dpi, new Size(700, 805));
        var rail = ShelfPlacement.RailBounds(area, bounds.Top, 8, 116, edge == "Left");
        Assert.True(area.Contains(bounds));
        Assert.True(area.Contains(rail));
        Assert.Equal(bounds.Top, rail.Top);
        Assert.Equal(edge == "Left" ? area.Left : area.Right, edge == "Left" ? bounds.Left : bounds.Right);
        Assert.Equal(ShelfPlacement.Pixels(410, dpi), bounds.Width);
    }

    [Fact]
    public void EachDisplayRetainsItsOwnGeometryWhenPresent()
    {
        var settings = new ShelfSettings { Floating = true, FloatingMonitor = "external" };
        settings.FloatingWindows["external"] = new WindowGeometry(150, 310, 400, 600);
        settings.FloatingWindows["laptop"] = new WindowGeometry(25, 40, 380, 430);
        var area = new Rectangle(0, 0, 1920, 1080);
        Assert.Equal(new Rectangle(25, 40, 380, 430),
            ShelfPlacement.Resolve(settings, "laptop", area, 96, Size.Empty));
        settings.FloatingWindows.Clear();
        Assert.Equal(new Rectangle(760, 255, 400, 570),
            ShelfPlacement.Resolve(settings, "laptop", area, 96, new Size(400, 570)));
    }

    [Fact]
    public void RaisingDockDoesNotDriftAfterRepeatedDpiConversions()
    {
        var area = new Rectangle(0, 0, 2560, 1528);
        var bounds = new Rectangle(1960, 322 - 132, 600, 854);
        var settings = new ShelfSettings { DockEdge = "Right" };
        for (int i = 0; i < 100; i++)
        {
            settings.DockedWindows["test"] = ShelfPlacement.Remember(bounds, area, 144);
            bounds = ShelfPlacement.Resolve(settings, "test", area, 144, Size.Empty);
            Assert.Equal(190, bounds.Y);
        }
    }

    [Fact]
    public void EdgeStripTracksTheShelfTopAsTheShelfMovesUp()
    {
        var area = new Rectangle(-1280, 30, 1280, 900);
        var before = ShelfPlacement.RailBounds(area, 390, 8, 116, left: false);
        var after = ShelfPlacement.RailBounds(area, 110, 8, 116, left: false);
        var expanded = ShelfPlacement.RailBounds(area, 110, 138, 165, left: false);
        Assert.Equal(new Rectangle(-8, 390, 8, 116), before);
        Assert.Equal(new Rectangle(-8, 110, 8, 116), after);
        Assert.Equal(new Rectangle(-138, 110, 138, 165), expanded);
        Assert.Equal(new Rectangle(-1280, 30, 8, 116), ShelfPlacement.RailBounds(area, -40, 8, 116, left: true));
        Assert.Equal(new Rectangle(-8, 900, 8, 30), ShelfPlacement.RailBounds(area, 900, 8, 116, left: false));
    }
    [Fact]
    public void RestoresMonitorRelativeGeometryAtADifferentScale()
    {
        var sourceMonitor = new Rectangle(-1920, -300, 1920, 1080);
        var screenBounds = new Rectangle(-1770, -150, 600, 660);
        var geometry = ShelfPlacement.Remember(screenBounds, sourceMonitor, 144);
        Assert.Equal(new WindowGeometry(100, 100, 400, 440), geometry);

        var nextMonitor = new Rectangle(1920, 100, 1920, 1080);
        Assert.Equal(new Rectangle(2020, 200, 400, 440), ShelfPlacement.Restore(geometry, nextMonitor, 96));
    }

    [Fact]
    public void RestoresIntoWorkAreaIfSavedLocationNoLongerFits()
    {
        var area = new Rectangle(0, 0, 1280, 720);
        var saved = new WindowGeometry(1430, 620, 1500, 580);
        Assert.Equal(new Rectangle(0, 140, 1280, 580), ShelfPlacement.Restore(saved, area, 96));
    }

    [Fact]
    public void SnapsOnlyNearAnEdgeAndUsesMonitorScale()
    {
        var area = new Rectangle(-1600, 0, 1600, 1000);
        Assert.Equal("Left", ShelfPlacement.SnapEdge(new Rectangle(-1570, 90, 420, 560), area, 144));
        Assert.Null(ShelfPlacement.SnapEdge(new Rectangle(-1570, 90, 420, 560), area, 96));
        Assert.Equal("Right", ShelfPlacement.SnapEdge(new Rectangle(-440, 100, 420, 560), area, 96));
        Assert.Null(ShelfPlacement.SnapEdge(new Rectangle(-1300, 100, 420, 560), area, 144));
    }
}
