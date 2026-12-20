namespace Embedding.Api.Utils;

/// <summary>
/// Helper class for estimating token counts from text.
/// Uses a simple approximation: tokens ≈ characters / 4.
/// </summary>
public static class TokenEstimator
{
    /// <summary>
    /// Estimates the token count for the given text.
    /// Uses a rough approximation of 4 characters per token.
    /// </summary>
    public static int EstimateTokens(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        // Simple approximation: ~4 characters per token on average
        return Math.Max(1, (int)Math.Ceiling(text.Length / 4.0));
    }
}
