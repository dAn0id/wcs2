using Microsoft.Extensions.Logging;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class ConfigTokenPermissionsTests : IDisposable
{
    private const UnixFileMode Mode0644 =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode Mode0600 = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _tempDir;

    public ConfigTokenPermissionsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wcs2-cfg-perm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best-effort */ }
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    [Theory]
    [InlineData(true, true)]   // 0644 + token -> warn
    [InlineData(false, false)] // 0644 without token -> no warn
    public void ShouldWarn_GroupOrWorldReadableWithToken(bool hasToken, bool expected)
        => Assert.Equal(expected, ConfigTokenPermissions.ShouldWarn(Mode0644, hasToken));

    [Fact]
    public void ShouldWarn_OwnerOnlyOrUnknownMode_NeverWarns()
    {
        Assert.False(ConfigTokenPermissions.ShouldWarn(Mode0600, hasToken: true));
        Assert.False(ConfigTokenPermissions.ShouldWarn(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite, hasToken: true));
        // null mode covers Windows / unreadable mode
        Assert.False(ConfigTokenPermissions.ShouldWarn(null, hasToken: true));
        Assert.True(ConfigTokenPermissions.ShouldWarn(
            Mode0600 | UnixFileMode.OtherRead, hasToken: true));
    }

    [Fact]
    public void BuildWarning_NamesPathModeAndChmod_WithoutTokenValue()
    {
        string warning = ConfigTokenPermissions.BuildWarning("/srv/wcs.json", Mode0644);
        Assert.Contains("/srv/wcs.json", warning);
        Assert.Contains("0644", warning);
        Assert.Contains("chmod 600", warning);
        Assert.Equal("0600", ConfigTokenPermissions.FormatMode(Mode0600));
    }

    [Fact]
    public void LoadConfig_WorldReadableWithToken_WarnsExactlyOnceAndNeverLogsToken()
    {
        if (OperatingSystem.IsWindows())
            return;

        string cfgPath = Path.Combine(_tempDir, "wcs.json");
        File.WriteAllText(cfgPath, "{\"github_token\": \"ghp_secret_never_logged\"}");
        File.SetUnixFileMode(cfgPath, Mode0644);

        var logger = new CapturingLogger();
        new RaceRegistry(logger).LoadConfig(_tempDir);

        var warnings = logger.Entries.Where(e => e.Level == LogLevel.Warning).ToList();
        Assert.Single(warnings);
        Assert.Contains("chmod 600", warnings[0].Message);
        Assert.DoesNotContain(logger.Entries, e => e.Message.Contains("ghp_secret_never_logged", StringComparison.Ordinal));
        // No auto-chmod: permissions stay as the admin left them
        Assert.Equal(Mode0644, File.GetUnixFileMode(cfgPath));
    }

    [Fact]
    public void LoadConfig_OwnerOnlyOrNoToken_DoesNotWarn()
    {
        if (OperatingSystem.IsWindows())
            return;

        string cfgPath = Path.Combine(_tempDir, "wcs.json");

        File.WriteAllText(cfgPath, "{\"github_token\": \"ghp_secret_never_logged\"}");
        File.SetUnixFileMode(cfgPath, Mode0600);
        var logger = new CapturingLogger();
        new RaceRegistry(logger).LoadConfig(_tempDir);
        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Warning);

        File.WriteAllText(cfgPath, "{\"kill_xp\": 10}");
        File.SetUnixFileMode(cfgPath, Mode0644);
        logger = new CapturingLogger();
        new RaceRegistry(logger).LoadConfig(_tempDir);
        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Warning);
    }
}
