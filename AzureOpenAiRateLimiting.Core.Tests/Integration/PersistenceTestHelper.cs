namespace AzureOpenAiRateLimiting.Core.Tests.Integration;

/// <summary>
/// Helper for managing temporary directories and files during persistence tests.
/// Provides utilities for simulating application restart scenarios.
/// </summary>
public class PersistenceTestHelper : IDisposable
{
    private readonly List<string> _createdDirectories = new();
    private bool _disposed;

    /// <summary>
    /// Creates a new temporary directory for persistence testing.
    /// </summary>
    /// <param name="prefix">Optional prefix for the directory name</param>
    /// <returns>Path to the created directory</returns>
    public string CreateTempDirectory(string prefix = "persistence_test")
    {
        var dirName = $"{prefix}_{Guid.NewGuid():N}";
        var path = Path.Combine(Path.GetTempPath(), dirName);
        Directory.CreateDirectory(path);
        _createdDirectories.Add(path);
        return path;
    }

    /// <summary>
    /// Creates a subdirectory within an existing temp directory.
    /// </summary>
    /// <param name="parentDir">Parent directory path</param>
    /// <param name="subDirName">Name of the subdirectory</param>
    /// <returns>Full path to the subdirectory</returns>
    public string CreateSubDirectory(string parentDir, string subDirName)
    {
        var path = Path.Combine(parentDir, subDirName);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Simulates an application restart by clearing in-memory state
    /// while keeping persistence files intact.
    /// </summary>
    /// <param name="persistenceDir">The persistence directory</param>
    /// <returns>A restart context with the directory path</returns>
    public RestartContext SimulateRestart(string persistenceDir)
    {
        // Verify directory still exists
        if (!Directory.Exists(persistenceDir))
        {
            throw new DirectoryNotFoundException($"Persistence directory not found: {persistenceDir}");
        }

        return new RestartContext(persistenceDir, GetPersistenceFiles(persistenceDir));
    }

    /// <summary>
    /// Gets all persistence files in a directory.
    /// </summary>
    /// <param name="directory">Directory to search</param>
    /// <param name="extension">Optional file extension filter (e.g., ".json")</param>
    /// <returns>List of file paths</returns>
    public IReadOnlyList<string> GetPersistenceFiles(string directory, string? extension = null)
    {
        if (!Directory.Exists(directory))
        {
            return Array.Empty<string>();
        }

        var files = Directory.GetFiles(directory);

        if (!string.IsNullOrEmpty(extension))
        {
            files = files.Where(f => Path.GetExtension(f).Equals(extension, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        return files.ToList().AsReadOnly();
    }

    /// <summary>
    /// Verifies that persistence files exist and have content.
    /// </summary>
    /// <param name="directory">Directory to check</param>
    /// <param name="minFileCount">Minimum expected number of files</param>
    /// <returns>True if persistence files exist with content</returns>
    public bool PersistenceFilesExist(string directory, int minFileCount = 1)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        var files = Directory.GetFiles(directory);
        return files.Length >= minFileCount && files.All(f => new FileInfo(f).Length > 0);
    }

    /// <summary>
    /// Reads the content of a persistence file.
    /// </summary>
    /// <param name="filePath">Path to the file</param>
    /// <returns>File content as string</returns>
    public string ReadPersistenceFile(string filePath)
    {
        return File.ReadAllText(filePath);
    }

    /// <summary>
    /// Waits for persistence files to be created (with timeout).
    /// </summary>
    /// <param name="directory">Directory to monitor</param>
    /// <param name="expectedFileCount">Minimum number of files to wait for</param>
    /// <param name="timeoutMs">Timeout in milliseconds</param>
    /// <param name="pollIntervalMs">Polling interval in milliseconds</param>
    /// <returns>True if files were created within timeout</returns>
    public async Task<bool> WaitForPersistenceFilesAsync(
        string directory,
        int expectedFileCount = 1,
        int timeoutMs = 5000,
        int pollIntervalMs = 100)
    {
        var startTime = DateTime.UtcNow;

        while ((DateTime.UtcNow - startTime).TotalMilliseconds < timeoutMs)
        {
            if (Directory.Exists(directory))
            {
                var files = Directory.GetFiles(directory);
                if (files.Length >= expectedFileCount)
                {
                    return true;
                }
            }

            await Task.Delay(pollIntervalMs);
        }

        return false;
    }

    /// <summary>
    /// Cleans up all created temporary directories.
    /// </summary>
    public void Cleanup()
    {
        foreach (var dir in _createdDirectories)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // Best effort cleanup
            }
        }
        _createdDirectories.Clear();
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            Cleanup();
            _disposed = true;
        }
    }
}

/// <summary>
/// Context for simulating an application restart.
/// </summary>
public class RestartContext
{
    /// <summary>
    /// Path to the persistence directory.
    /// </summary>
    public string PersistenceDirectory { get; }

    /// <summary>
    /// Files present at the time of restart.
    /// </summary>
    public IReadOnlyList<string> Files { get; }

    public RestartContext(string persistenceDirectory, IReadOnlyList<string> files)
    {
        PersistenceDirectory = persistenceDirectory;
        Files = files;
    }

    /// <summary>
    /// Verifies that expected files are present.
    /// </summary>
    /// <param name="expectedFiles">List of expected file names (not full paths)</param>
    /// <returns>True if all expected files exist</returns>
    public bool HasFiles(params string[] expectedFiles)
    {
        var fileNames = Files.Select(f => Path.GetFileName(f)).ToList();
        return expectedFiles.All(expected => fileNames.Contains(expected));
    }
}
