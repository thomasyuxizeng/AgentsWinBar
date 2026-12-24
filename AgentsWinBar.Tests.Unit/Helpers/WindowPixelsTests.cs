using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class WindowPixelsTests
{
    [TestMethod]
    [DataRow(1.0, 400)]
    [DataRow(1.25, 400)]
    [DataRow(1.5, 400)]
    [DataRow(2.0, 533)]
    [DataRow(3.0, 800)]
    [DataRow(0.0, 400)]
    [DataRow(double.NaN, 400)]
    public void For_KeepsThePixelsUpTo150PercentAndGrowsBeyond(double scale, int expected) =>
        WindowPixels.For(400, scale).Should().Be(expected);
}
