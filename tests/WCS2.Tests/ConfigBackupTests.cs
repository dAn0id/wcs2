using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class ConfigBackupTests : IDisposable
{
    private readonly string _tempDir;

    public ConfigBackupTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wcs2-cfg-bak-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public void FirstSave_CreatesConfigWithoutBackup()
    {
        var logger = new CapturingLogger();
        var registry = new RaceRegistry(logger);

        Assert.True(registry.SaveConfig(_tempDir, new WcsConfig { KillXp = 33 }));

        Assert.True(File.Exists(Path.Combine(_tempDir, "wcs.json")));
        Assert.False(File.Exists(Path.Combine(_tempDir, "wcs.json.bak")));
        Assert.False(File.Exists(Path.Combine(_tempDir, "wcs.json.bak.tmp")));
    }

    [Fact]
    public void SecondSave_BacksUpPreviousValidJsoncExactly_WithoutLoggingContents()
    {
        var logger = new CapturingLogger();
        var registry = new RaceRegistry(logger);
        string cfgPath = Path.Combine(_tempDir, "wcs.json");
        string bakPath = Path.Combine(_tempDir, "wcs.json.bak");

        const string previousJsonc = """
        {
          // manual comment that serializer would drop
          "kill_xp": 42,
          "github_token": "ghp_super_secret_should_never_be_logged",
        }
        """;
        File.WriteAllText(cfgPath, previousJsonc);

        Assert.True(registry.SaveConfig(_tempDir, new WcsConfig { KillXp = 99 }));

        Assert.True(File.Exists(bakPath));
        Assert.Equal(previousJsonc, File.ReadAllText(bakPath));
        Assert.Contains("\"kill_xp\": 99", File.ReadAllText(cfgPath));
        Assert.DoesNotContain(logger.Entries, e => e.Message.Contains("ghp_super_secret", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("wcs.json.bak"));
    }

    [Fact]
    public void CorruptExistingConfig_DoesNotOverwritePriorValidBackup()
    {
        var logger = new CapturingLogger();
        var registry = new RaceRegistry(logger);
        string cfgPath = Path.Combine(_tempDir, "wcs.json");
        string bakPath = Path.Combine(_tempDir, "wcs.json.bak");

        const string goodBackup = "{\"kill_xp\": 55}";
        File.WriteAllText(bakPath, goodBackup);
        File.WriteAllText(cfgPath, "{ broken json !!!");

        Assert.True(registry.SaveConfig(_tempDir, new WcsConfig { KillXp = 77 }));

        Assert.Equal(goodBackup, File.ReadAllText(bakPath));
        Assert.Contains("\"kill_xp\": 77", File.ReadAllText(cfgPath));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Skipping wcs.json.bak"));
    }

    [Fact]
    public void BackupFailure_DoesNotBlockSave_AndLogsWarning()
    {
        var logger = new CapturingLogger();
        var registry = new RaceRegistry(logger);
        string cfgPath = Path.Combine(_tempDir, "wcs.json");
        string bakPath = Path.Combine(_tempDir, "wcs.json.bak");

        File.WriteAllText(cfgPath, "{\"kill_xp\": 20}");
        // Blocking directory at wcs.json.bak forces File.Move to fail
        Directory.CreateDirectory(bakPath);

        Assert.True(registry.SaveConfig(_tempDir, new WcsConfig { KillXp = 88 }));

        Assert.Contains("\"kill_xp\": 88", File.ReadAllText(cfgPath));
        Assert.False(File.Exists(Path.Combine(_tempDir, "wcs.json.bak.tmp")));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Failed to back up"));
    }

    [Fact]
    public void BackupAndOverwrittenConfig_PreserveRestrictedUnixPermissions()
    {
        if (OperatingSystem.IsWindows())
            return;

        var logger = new CapturingLogger();
        var registry = new RaceRegistry(logger);
        string cfgPath = Path.Combine(_tempDir, "wcs.json");
        string bakPath = Path.Combine(_tempDir, "wcs.json.bak");

        File.WriteAllText(cfgPath, "{\"kill_xp\": 20}");
        UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(cfgPath, ownerOnly);

        Assert.True(registry.SaveConfig(_tempDir, new WcsConfig { KillXp = 60 }));

        Assert.Equal(ownerOnly, File.GetUnixFileMode(bakPath));
        Assert.Equal(ownerOnly, File.GetUnixFileMode(cfgPath));
    }
}
