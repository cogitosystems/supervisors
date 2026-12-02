using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Secrets.Tests;

/// <summary>A temporary data folder, deleted with the test.</summary>
public abstract class DataFolderTest : IDisposable
{
    protected DataFolderTest()
    {
        this.Folder = Path.Combine(Path.GetTempPath(), "cogito-secrets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.Folder);
    }

    protected string Folder { get; }

    protected string StorePath => StoreKeys.StorePath(this.Folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(this.Folder, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>A key of one repeated byte, so that two tests' keys differ visibly.</summary>
    protected static byte[] Key(byte fill)
    {
        var key = new byte[StoreKeys.Size];
        Array.Fill(key, fill);
        return key;
    }

    /// <summary>The refusal <paramref name="action"/> ends in.</summary>
    protected static StoreKeyException Refusal(Action action)
    {
        try
        {
            action();
        }
        catch (StoreKeyException ex)
        {
            return ex;
        }

        throw new InvalidOperationException("Expected a StoreKeyException and none was thrown.");
    }

    protected static IConfiguration Configuration(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(value => new KeyValuePair<string, string?>(value.Key, value.Value)))
            .Build();
}

/// <summary>A source handing out a fixed key.</summary>
internal sealed class FixedStoreKey(byte[] key) : IStoreKeySource
{
    public string Description => "the test's own source";

    public byte[] Read(string dataDirectory) => (byte[])key.Clone();
}

/// <summary>A logger that keeps what it is given.</summary>
internal sealed class ListLogger : ILogger
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IEnumerable<string> Warnings => this.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message);

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        this.Entries.Add((logLevel, formatter(state, exception)));
}

internal sealed class TestEnvironment(string name) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = name;

    public string ApplicationName { get; set; } = "test";

    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
