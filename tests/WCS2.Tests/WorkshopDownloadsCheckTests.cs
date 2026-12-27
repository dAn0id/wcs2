using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// WorkshopDownloads.Check/Reload decision cores: live ConVar, server command
// and console are faked, so the status wording, fix behavior and error
// mapping are asserted without a running CS2 server.
public sealed class WorkshopDownloadsCheckTests
{
    private sealed class Fake
    {
        public string Saved = "1";
        public bool? Live = true;
        public int EnableCalls;
        public readonly List<string> Printed = new();
        public Exception? ConfigureError;

        public string Check(bool fix) => WorkshopDownloads.CheckCore(fix,
            configure: () => ConfigureError != null ? throw ConfigureError : Saved,
            readLive: Live == null ? null : () => Live.Value,
            enableLive: () => { EnableCalls++; Live = true; },
            print: Printed.Add);
    }

    [Fact]
    public void Check_ConfigAndLiveEnabled_SuggestsReload()
    {
        var fake = new Fake();
        Assert.Equal("Config 1, live 1. Reload current map to request updates.", fake.Check(fix: false));
        Assert.Equal(0, fake.EnableCalls);
        Assert.Empty(fake.Printed);
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("missing", true)]
    [InlineData("1", false)]
    [InlineData("0", false)]
    public void Check_NotFullyEnabled_SuggestsFixWithoutEnabling(string saved, bool live)
    {
        var fake = new Fake { Saved = saved, Live = live };
        Assert.Equal($"Config {saved}, live {(live ? 1 : 0)}. Run wcs_workshop fix.", fake.Check(fix: false));
        Assert.Equal(0, fake.EnableCalls);
    }

    [Fact]
    public void Check_FixEnablesLiveConVarAndReportsReload()
    {
        var fake = new Fake { Saved = "1", Live = false };
        Assert.Equal("Config 1, live 1. Reload current map to request updates.", fake.Check(fix: true));
        Assert.Equal(1, fake.EnableCalls);
    }

    [Fact]
    public void Check_FixDoesNotEnableAlreadyEnabledLiveConVar()
    {
        var fake = new Fake { Saved = "1", Live = true };
        fake.Check(fix: true);
        Assert.Equal(0, fake.EnableCalls);
    }

    [Fact]
    public void Check_FixButLiveStaysOff_AsksToRecheckBeforeReloading()
    {
        // The enable command is fire-and-forget: if the ConVar still reads 0
        // afterwards, the admin must not reload on a false promise.
        int enables = 0;
        string result = WorkshopDownloads.CheckCore(fix: true,
            configure: () => "1",
            readLive: () => false,
            enableLive: () => enables++,
            print: _ => { });
        Assert.Equal("Config 1, live 0. Recheck live value before reloading.", result);
        Assert.Equal(1, enables);
    }

    [Fact]
    public void Check_LiveConVarMissing_ReportsUnavailableAndNeverEnables()
    {
        var fake = new Fake { Saved = "0", Live = null };
        Assert.Equal("Config 0, live unavailable. Check MultiAddonManager and restart CS2.",
            fake.Check(fix: true));
        Assert.Equal(0, fake.EnableCalls);
    }

    [Fact]
    public void Check_AmbiguousConfig_ReturnsReviewMessageWithoutConsoleNoise()
    {
        var fake = new Fake
        {
            ConfigureError = new InvalidDataException(
                "Duplicate or ambiguous mount setting. Review multiaddonmanager.cfg.")
        };
        Assert.Equal("Duplicate or ambiguous mount setting. Review multiaddonmanager.cfg.",
            fake.Check(fix: true));
        Assert.Empty(fake.Printed);
        Assert.Equal(0, fake.EnableCalls);
    }

    [Fact]
    public void Check_MissingConfig_PointsToConsolePath()
    {
        var fake = new Fake
        {
            ConfigureError = new FileNotFoundException("missing", "/game/cfg/multiaddonmanager/multiaddonmanager.cfg")
        };
        Assert.Equal("Workshop config missing. Check the path in the server console.", fake.Check(fix: false));
        Assert.Equal(
            new[] { "[WCS2] Workshop configuration not found at /game/cfg/multiaddonmanager/multiaddonmanager.cfg" },
            fake.Printed);
    }

    [Fact]
    public void Check_AccessDenied_ReportsPermissionsProblem()
    {
        var fake = new Fake { ConfigureError = new UnauthorizedAccessException("denied by OS") };
        Assert.Equal("Access denied. Check game server permissions for multiaddonmanager.cfg.",
            fake.Check(fix: true));
        Assert.Equal(new[] { "[WCS2] mm_addon_mount_download: denied by OS" }, fake.Printed);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(ArgumentException))]
    public void Check_IoAndArgumentErrors_ReportGenericConfigError(Type errorType)
    {
        var fake = new Fake
        {
            ConfigureError = (Exception)Activator.CreateInstance(errorType, "boom")!
        };
        Assert.Equal("Workshop config error. Check server console.", fake.Check(fix: false));
        Assert.Equal(new[] { "[WCS2] mm_addon_mount_download: boom" }, fake.Printed);
    }

    [Fact]
    public void Check_UnexpectedError_Propagates()
    {
        var fake = new Fake { ConfigureError = new InvalidOperationException("bug") };
        Assert.Throws<InvalidOperationException>(() => fake.Check(fix: false));
    }

    [Fact]
    public void Reload_SameMap_SchedulesChangelevelForNextFrame()
    {
        string map = "de_dust2";
        Action? deferred = null;
        var executed = new List<string>();
        string result = WorkshopDownloads.ReloadCore("de_dust2",
            currentMap: () => map,
            nextFrame: cb => deferred = cb,
            execute: executed.Add);
        Assert.Equal("Reloading de_dust2", result);
        Assert.Empty(executed); // nothing runs before the next frame
        deferred!();
        Assert.Equal(new[] { "changelevel de_dust2" }, executed);
    }

    [Fact]
    public void Reload_MapChangedBeforeNextFrame_CancelsDeferredReload()
    {
        string map = "de_dust2";
        Action? deferred = null;
        var executed = new List<string>();
        WorkshopDownloads.ReloadCore("de_dust2",
            currentMap: () => map,
            nextFrame: cb => deferred = cb,
            execute: executed.Add);
        map = "de_mirage";
        deferred!();
        Assert.Empty(executed);
    }

    [Theory]
    [InlineData("de_dust2", "de_mirage")]
    [InlineData("de_dust2;quit", "de_dust2;quit")]
    [InlineData("", "")]
    public void Reload_ChangedOrUnsupportedMap_NeverSchedules(string expected, string current)
    {
        bool scheduled = false;
        string result = WorkshopDownloads.ReloadCore(expected,
            currentMap: () => current,
            nextFrame: _ => scheduled = true,
            execute: _ => Assert.Fail("must not execute"));
        Assert.Equal("Map changed or unsupported name. Reload cancelled.", result);
        Assert.False(scheduled);
    }
}
