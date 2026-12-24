using AwesomeAssertions;
using AgentsWinBar.Helpers;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class BurndownGeometryTests
{
    [TestMethod]
    public void Y_WhenAtTheLimitOrEmpty_KeepsTheInsetFree()
    {
        BurndownGeometry.Y(100, 88, 4).Should().Be(4);
        BurndownGeometry.Y(0, 88, 4).Should().Be(84);
        BurndownGeometry.Y(50, 88, 4).Should().Be(44);
    }

    [TestMethod]
    public void Y_WhenOutsideZeroToHundred_DrawsOnTheNearestEdgeLine()
    {
        BurndownGeometry.Y(140, 88, 4).Should().Be(4);
        BurndownGeometry.Y(-5, 88, 4).Should().Be(84);
        BurndownGeometry.Y(double.NaN, 88, 4).Should().Be(84);
    }

    [TestMethod]
    public void Y_WhenInsetLargerThanHalfThePlot_StaysInsideThePlot()
    {
        BurndownGeometry.Y(100, 6, 4).Should().Be(3);
        BurndownGeometry.Y(0, 6, 4).Should().Be(3);
    }
}
