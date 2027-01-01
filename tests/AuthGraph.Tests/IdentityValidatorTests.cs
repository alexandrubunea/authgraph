using AuthGraph.Utils;

namespace AuthGraph.Tests;

public class IdentityValidatorTests
{
    [Theory]
    [InlineData("  user@example.com  ", "user@example.com")]
    [InlineData(" abcd ", "abcd")]
    public void Valid_ids_are_trimmed(string input, string expected)
    {
        Assert.True(IdentityValidator.TryNormalizeExternalId(input, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Fact]
    public void Length_limits_apply_after_trimming()
    {
        Assert.True(IdentityValidator.TryNormalizeExternalId($" {new string('a', 256)} ", out var normalized));
        Assert.Equal(256, normalized.Length);
        Assert.False(IdentityValidator.TryNormalizeExternalId(new string('a', 257), out normalized));
        Assert.Equal(string.Empty, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" abc ")]
    [InlineData("ab\ncd")]
    [InlineData("ab\u200bcd")]
    [InlineData("ab\ufffdcd")]
    [InlineData("ab\ud800cd")]
    public void Invalid_ids_are_rejected(string? input)
    {
        Assert.False(IdentityValidator.TryNormalizeExternalId(input, out var normalized));
        Assert.Equal(string.Empty, normalized);
    }
}
