using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class BankedResetLineTests
{
    private static readonly DateTime Now = new(2026, 12, 25, 6, 0, 0, DateTimeKind.Utc);
    private static BankedResets Resets(params BankedReset[] items) => new() { Items = items };

    [TestMethod]
    public void For_WhenNothingIsBankedOrKnown_HasNoLine()
    {
        BankedResetLine.For(null, Now).Should().BeEmpty();
        BankedResetLine.For(Resets(), Now).Should().BeEmpty();
        BankedResetLine.For(Resets(new BankedReset(BankedResetKind.Full, 0)), Now).Should().BeEmpty();
        BankedResetLine.For(Resets(new BankedReset(BankedResetKind.Full, 1, Now)), Now).Should().BeEmpty("it expired since it was read");
    }

    [TestMethod]
    public void For_HasALineAKind_InAFixedOrder()
    {
        var lines = BankedResetLine.For(Resets(new(BankedResetKind.Fable, 1), new(BankedResetKind.Weekly, 1), new(BankedResetKind.Session, 2, Now.AddHours(76)),
            new(BankedResetKind.Full, 1, Now.AddHours(76))), Now);

        lines.Select(l => (l.Name, l.Count, l.Expiry)).Should().Equal(("Full reset", "1 banked", "expires in 3d 4h"),
            ("5-hour reset", "2 banked", "next expires in 3d 4h"), ("Weekly reset", "1 banked", ""), ("Fable reset", "1 banked", ""));
    }

    [TestMethod]
    public void For_WhenSeveralExpireApart_CountsThemAndShowsTheFirst()
    {
        var line = BankedResetLine.For(Resets(new(BankedResetKind.Any, 1, Now.AddDays(20)), new(BankedResetKind.Any, 1, Now.AddDays(-1)),
            new(BankedResetKind.Any, 1, Now.AddHours(76)), new(BankedResetKind.Any, 1)), Now).Single();

        (line.Name, line.Count, line.Expiry).Should().Be(("Resets", "3 banked", "next expires in 3d 4h"));
        var tip = line.Tip.Split('\n');
        tip.Should().HaveCount(4);
        tip[0].Should().Be("Resets: 3 banked");
        tip[1].Should().Be("Refills: usage limits");
        tip[2].Should().StartWith("1 expires: in 3d 4h · ");
        tip[3].Should().StartWith("1 expires: in 20d 0h · ");
        line.Spoken.Should().Be("Resets 3 banked, next expires in 3d 4h");
    }

    [TestMethod]
    [DataRow(60, StateEmphasis.Chip)]
    [DataRow(61, StateEmphasis.Caution)]
    [DataRow(720, StateEmphasis.Caution)]
    [DataRow(721, StateEmphasis.Plain)]
    public void For_Emphasis_FollowsTheChipRule(int minutes, StateEmphasis expected)
    {
        var resets = Resets(new BankedReset(BankedResetKind.Full, 1, Now.AddMinutes(minutes)));

        BankedResetLine.For(resets, Now).Single().Emphasis.Should().Be(expected);
        BankedResetLine.For(resets, Now, isOld: true).Single().Emphasis.Should().Be(StateEmphasis.Plain, "it may be used by now");
    }

    [TestMethod]
    public void For_WithoutAnExpiry_IsNeverUrgent() =>
        BankedResetLine.For(Resets(new BankedReset(BankedResetKind.Any, 2)), Now).Single().Emphasis.Should().Be(StateEmphasis.Plain);
}
