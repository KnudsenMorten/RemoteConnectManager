using Rcm.Core;
using Xunit;

namespace Rcm.Core.Tests;

public class WhatsNewTests
{
    [Theory]
    [InlineData("1.0.12", null, true)]
    [InlineData("1.0.12", "", true)]
    [InlineData("1.0.12", "not a version", true)]
    [InlineData("1.0.12", "1.0.7", true)]
    [InlineData("1.0.12", "1.0.12\r\n", false)]
    [InlineData("1.0.12", "1.0.13", false)]
    [InlineData(null, null, false)]
    public void Something_new_is_marked_until_it_has_been_opened(string? newest, string? seen, bool unread) =>
        Assert.Equal(unread, WhatsNew.IsUnread(newest, seen));

    [Fact]
    public void Versions_are_compared_as_numbers() => Assert.Equal("1.0.12", WhatsNew.Newest(["1.0.7", "1.0.12", "1.0.2"]));

    [Fact]
    public void Nothing_is_newest_when_there_is_nothing() => Assert.Null(WhatsNew.Newest([]));
}
