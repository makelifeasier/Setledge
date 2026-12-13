using Xunit;

namespace Setledge.Tests;

public sealed class PlacementTests
{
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
