using AwesomeAssertions;
using AgentsWinBar.Helpers;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class CardDropMathTests
{
    /// <summary>Columns 100 wide, 16 apart: the first holds a (0-100) and b (116-216), the second c (0-50), the third nothing.</summary>
    private static readonly DropColumn[] Columns =
    [
        new(0, 100, 0, [new("a", 0, 100), new("b", 116, 216)]), new(116, 216, 0, [new("c", 0, 50)]), new(232, 332, 10, [])
    ];

    private static DropSpot? Find(double x, double y, string dragged) => CardDropMath.Find(Columns, x, y, dragged, 16);

    [TestMethod]
    public void Find_AboveACardsMiddle_LandsAboveIt() => Find(50, 40, "c").Should().Be(new DropSpot(0, "a", false, -8));

    [TestMethod]
    public void Find_BetweenTwoCards_LandsAboveTheLowerOne() => Find(50, 120, "c").Should().Be(new DropSpot(0, "b", false, 108));

    [TestMethod]
    public void Find_BelowTheLastCard_LandsBelowIt() => Find(150, 900, "a").Should().Be(new DropSpot(1, "c", true, 58));

    [TestMethod]
    public void Find_InAnEmptyColumn_HasNoAnchor() => Find(300, 500, "a").Should().Be(new DropSpot(2, null, false, 10));

    [TestMethod]
    [DataRow(-500.0, 0)]
    [DataRow(105.0, 0)]
    [DataRow(112.0, 1)]
    [DataRow(9999.0, 2)]
    public void Find_OutsideEveryColumn_UsesTheNearest(double x, int column) => Find(x, 10, "none")!.Value.Column.Should().Be(column);

    [TestMethod]
    // Over itself, and in the gaps right above and below itself
    [DataRow(50.0, 20.0, "a")]
    [DataRow(50.0, 120.0, "a")]
    [DataRow(50.0, 120.0, "b")]
    [DataRow(50.0, 900.0, "b")]
    [DataRow(150.0, 10.0, "C")]
    public void Find_WhereTheCardAlreadyIs_IsNoSpot(double x, double y, string dragged) => Find(x, y, dragged).Should().BeNull();

    [TestMethod]
    public void Find_WithoutColumnsOrAPosition_IsNull()
    {
        CardDropMath.Find([], 0, 0, "a", 16).Should().BeNull();
        Find(double.NaN, 0, "a").Should().BeNull();
    }

    [TestMethod]
    [DataRow(60.0, 0)]
    [DataRow(210.0, 0)]
    [DataRow(290.0, 1)]
    [DataRow(900.0, 1)]
    public void Find_WhenColumnsAreUnderneathEachOther_UsesTheNearerOne(double y, int column)
    {
        DropColumn[] stacked = [new(0, 100, 36, [new("a", 36, 100)], 200), new(0, 100, 300, [], 420)];
        CardDropMath.Find(stacked, 50, y, "none", 16)!.Value.Column.Should().Be(column);
    }
}
