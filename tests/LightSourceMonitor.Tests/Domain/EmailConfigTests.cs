using LightSourceMonitor.Models;
using Xunit;

namespace LightSourceMonitor.Tests.Domain;

public class EmailConfigTests
{
    [Fact]
    public void MaxRecipientCount_IsEight()
    {
        Assert.Equal(8, EmailConfig.MaxRecipientCount);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(" ; ; ", "")]
    [InlineData("a@x.com", "a@x.com")]
    [InlineData(" a@x.com ", "a@x.com")]
    [InlineData(" a@x.com ; b@x.com ", "a@x.com;b@x.com")]
    [InlineData("a@x.com;;b@x.com", "a@x.com;b@x.com")]
    [InlineData("a@x.com, b@x.com", "a@x.com;b@x.com")]
    [InlineData("a@x.com; b@x.com, c@x.com ;", "a@x.com;b@x.com;c@x.com")]
    public void SplitRecipients_ToleratesSeparatorsAndWhitespace(string? stored, string expectedJoined)
    {
        var list = EmailConfig.SplitRecipients(stored);

        Assert.Equal(expectedJoined, string.Join(";", list));
    }
}
