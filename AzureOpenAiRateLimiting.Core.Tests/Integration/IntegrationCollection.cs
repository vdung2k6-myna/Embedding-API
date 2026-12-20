namespace AzureOpenAiRateLimiting.Core.Tests.Integration;

/// <summary>
/// xUnit test collection for integration tests that require shared test context.
/// Integration tests in this collection share setup/teardown for efficiency.
/// </summary>
[CollectionDefinition("IntegrationTests")]
public class IntegrationCollection : ICollectionFixture<IntegrationTestFixture>
{
    // This class has no code. Its purpose is to mark the collection
    // so that all tests in the collection share the same fixture instance.
}

/// <summary>
/// Shared fixture for integration tests providing common setup and teardown.
/// </summary>
public class IntegrationTestFixture : IDisposable
{
    public string TempDirectory { get; }

    public IntegrationTestFixture()
    {
        // Create a temporary directory for persistence tests
        TempDirectory = Path.Combine(Path.GetTempPath(), $"EmbeddingTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(TempDirectory);
    }

    public void Dispose()
    {
        // Clean up temporary directory
        try
        {
            if (Directory.Exists(TempDirectory))
            {
                Directory.Delete(TempDirectory, recursive: true);
            }
        }
        catch
        {
            // Best effort cleanup - don't throw from Dispose
        }
    }
}
