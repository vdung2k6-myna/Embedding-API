using AzureOpenAiRateLimiting.Core.Configuration;
using AzureOpenAiRateLimiting.Core.Extensions;
using Microsoft.Extensions.Options;

namespace AzureOpenAiRateLimiting.POC.Tests.Configuration;

public class RateLimitOptionsValidatorTests
{
    private readonly RateLimitOptionsValidator _validator = new();

    private RateLimitOptions CreateValidOptions()
    {
        return new RateLimitOptions
        {
            RequestsPerMinute = 900,
            TokensPerMinute = 150000,
            BatchSize = 16,
            MaxTokensPerChunk = 600,
            MaxRetryAttempts = 5,
            CircuitBreakerThreshold = 5,
            CircuitBreakerCooldownSeconds = 30,
            MaxConcurrency = 5
        };
    }

    [Fact]
    public void Validate_ValidOptions_ReturnsSuccess()
    {
        // Arrange
        var options = CreateValidOptions();

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_ZeroOrNegativeTokensPerMinute_ReturnsFailure(int tokensPerMinute)
    {
        // Arrange
        var options = CreateValidOptions() with { TokensPerMinute = tokensPerMinute };

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.True(result.Failed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_ZeroOrNegativeRequestsPerMinute_ReturnsFailure(int requestsPerMinute)
    {
        // Arrange
        var options = CreateValidOptions() with { RequestsPerMinute = requestsPerMinute };

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.True(result.Failed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(97)]
    public void Validate_InvalidBatchSize_ReturnsFailure(int batchSize)
    {
        // Arrange
        var options = CreateValidOptions() with { BatchSize = batchSize };

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.True(result.Failed);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(96)]
    public void Validate_ValidBatchSize_ReturnsSuccess(int batchSize)
    {
        // Arrange
        var options = CreateValidOptions() with { BatchSize = batchSize };

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_ZeroOrNegativeMaxTokensPerChunk_ReturnsFailure(int maxTokens)
    {
        // Arrange
        var options = CreateValidOptions() with { MaxTokensPerChunk = maxTokens };

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.True(result.Failed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_ZeroOrNegativeCircuitBreakerThreshold_ReturnsFailure(int threshold)
    {
        // Arrange
        var options = CreateValidOptions() with { CircuitBreakerThreshold = threshold };

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.True(result.Failed);
    }

    [Theory]
    [InlineData(-1)]
    public void Validate_NegativeMaxRetryAttempts_ReturnsFailure(int maxRetries)
    {
        // Arrange
        var options = CreateValidOptions() with { MaxRetryAttempts = maxRetries };

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.True(result.Failed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_ZeroOrNegativeMaxConcurrency_ReturnsFailure(int concurrency)
    {
        // Arrange
        var options = CreateValidOptions() with { MaxConcurrency = concurrency };

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.True(result.Failed);
    }

    [Fact]
    public void Validate_MultipleErrors_ReturnsFailure()
    {
        // Arrange
        var options = CreateValidOptions() with
        {
            TokensPerMinute = 0,
            RequestsPerMinute = 0,
            BatchSize = 0
        };

        // Act
        var result = _validator.Validate(null, options);

        // Assert
        Assert.True(result.Failed);
        // With multiple validation errors, the result should fail
        Assert.NotNull(result.FailureMessage);
        Assert.NotEmpty(result.FailureMessage);
    }
}
