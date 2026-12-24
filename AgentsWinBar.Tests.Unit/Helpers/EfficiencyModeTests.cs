using System.Diagnostics;
using AgentsWinBar.Helpers;
using AwesomeAssertions;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
[DoNotParallelize]
public sealed class EfficiencyModeTests
{
    [TestCleanup]
    public void Restore() => EfficiencyMode.Set(false);

    /// <summary>At idle priority the UI thread waits for every other program: a busy PC froze the strip for minutes.</summary>
    [TestMethod]
    public void Set_On_SavesPowerAndKeepsThePriorityClass()
    {
        var before = PriorityClass();

        EfficiencyMode.Set(true).Should().BeTrue();

        EfficiencyMode.IsOn().Should().BeTrue();
        PriorityClass().Should().Be(before).And.NotBe(ProcessPriorityClass.Idle);
    }

    [TestMethod]
    public void Set_OffAfterOn_LeavesTheChoiceToWindows()
    {
        EfficiencyMode.Set(true);

        EfficiencyMode.Set(false).Should().BeTrue();

        EfficiencyMode.IsOn().Should().BeFalse();
    }

    private static ProcessPriorityClass PriorityClass()
    {
        using var process = Process.GetCurrentProcess();
        return process.PriorityClass;
    }
}
