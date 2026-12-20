using Embedding.Api.Utils;
using FluentAssertions;
using Xunit;

namespace Embedding.Api.Tests.Utils;

public class TokenEstimatorTests
{
    [Theory]
    [InlineData("hell", 1)]          // 4 chars / 4 = 1 -> 1
    [InlineData("hello", 2)]         // 5 chars / 4 = 1.25 -> ceiling = 2
    [InlineData("hello world", 3)]   // 11 chars / 4 = 2.75 -> 3
    [InlineData("", 0)]               // Empty string -> 0
    [InlineData(null, 0)]             // Null -> 0
    public void EstimateTokens_ReturnsExpectedValue(string? input, int expected)
    {
        // Act
        var result = TokenEstimator.EstimateTokens(input!);

        // Assert
        result.Should().Be(expected);
    }

    [Fact]
    public void EstimateTokens_LongText_ReturnsReasonableEstimate()
    {
        // Arrange - 100 characters
        var text = new string('a', 100);

        // Act
        var result = TokenEstimator.EstimateTokens(text);

        // Assert - 100 / 4 = 25 tokens
        result.Should().Be(25);
    }
}
