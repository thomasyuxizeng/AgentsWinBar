using AwesomeAssertions;
using AgentsWinBar.Helpers;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class RefreshFailureTests
{
    [TestMethod]
    [DataRow("Usage request failed (HTTP 503)", "HTTP 503")]
    [DataRow("Response status code: 500", "HTTP 500")]
    [DataRow("HTTP 429", "Too many requests")]
    [DataRow("Rate limited, try later", "Too many requests")]
    [DataRow("Request timed out", "No answer")]
    [DataRow("Network error", "No connection")]
    [DataRow("No such host is known", "No connection")]
    // Numbers that are no status, and what it cannot name
    [DataRow("Read 503 lines", "")]
    [DataRow("Unexpected reply", "")]
    [DataRow("  ", "")]
    [DataRow(null, "")]
    public void Short_NamesTheCauseInAFewWords(string? error, string expected) => RefreshFailure.Short(error).Should().Be(expected);
}
