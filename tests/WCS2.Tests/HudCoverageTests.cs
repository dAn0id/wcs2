using System.Reflection;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Enum;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Hud;
using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

// HUD/menu helpers that do not need the native Panorama layout entity:
// skill-bar math, spend-menu labels/paging, WASD description splicing and
// the idle-state lifecycle. Rendering itself (Draw/Render/ListClick) talks
// to CCSCustomHudLayout and stays covered only on a live server.
public class HudCoverageTests
{
    private static T Uninit<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static void SetField(object target, string name, object? value)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
        {
            var field = type.GetFields(BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .FirstOrDefault(f => f.Name == name || f.Name == $"<{name}>k__BackingField" || f.Name == $"<{name}>P");
            if (field != null) { field.SetValue(target, value); return; }
        }
        throw new MissingFieldException(target.GetType().Name, name);
    }

    private static object? GetField(object target, string name)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
        {
            var field = type.GetFields(BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .FirstOrDefault(f => f.Name == name || f.Name == $"<{name}>k__BackingField" || f.Name == $"<{name}>P");
            if (field != null) return field.GetValue(target);
        }
        throw new MissingFieldException(target.GetType().Name, name);
    }

    // --- SkillHud math ---

    [Theory]
    [InlineData(0, false, 34)]   // count clamped to at least 8 slots
    [InlineData(8, false, 34)]
    [InlineData(8, true, 38)]
    [InlineData(16, false, 17)]
    [InlineData(16, true, 19)]
    [InlineData(100, true, 3)]
    public void ItemStep_ShrinksWithCountAndWidensWhenCentered(int count, bool centered, int expected)
        => Assert.Equal(expected, SkillHud.ItemStep(count, centered));

    [Theory]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]   // anchor preview shows while dead
    [InlineData(false, false, false, false)]
    [InlineData(true, true, true, false)]    // match panel always wins
    [InlineData(true, false, false, false)]
    public void ShowLiveBar_MatchPanelHidesPreviewAndLiveBar(bool panel, bool alive, bool preview, bool expected)
        => Assert.Equal(expected, SkillHud.ShowLiveBar(panel, alive, preview));

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(6, 100, 0)]
    [InlineData(7, 0, 0)]
    [InlineData(7, 6, 6)]
    [InlineData(7, 12, 0)]    // wraps back to the first page
    [InlineData(13, 6, 6)]
    [InlineData(13, 12, 12)]
    [InlineData(13, 18, 0)]
    [InlineData(18, 12, 12)]
    public void PageStart_CyclesFullPagesEverySixSeconds(int count, float time, int expected)
        => Assert.Equal(expected, SkillHud.PageStart(count, time));

    [Theory]
    [InlineData(10, 9.5f, false)]  // inside the pulse cooldown
    [InlineData(10, 9.2f, true)]   // exactly 0.8s later
    [InlineData(10, 5, true)]
    [InlineData(5, 10, true)]      // clock went backwards (new map): allow
    public void CanPulse_RateLimitsSkillFlashes(float now, float last, bool expected)
        => Assert.Equal(expected, SkillHud.CanPulse(now, last));

    [Theory]
    [InlineData(2, 1, false, 5, 5, true)]    // rank increased
    [InlineData(1, 1, true, 0, 3, true)]     // ultimate just became ready
    [InlineData(1, 1, true, 0, 0, false)]    // was already ready
    [InlineData(0, 0, true, 0, 3, false)]    // ultimate not learned yet
    [InlineData(1, 2, false, 0, 3, false)]   // refund does not flash
    [InlineData(1, 1, false, 0, 3, false)]   // non-ultimate cooldown end
    public void ShouldFlash_OnRankUpAndUltimateReady(int rank, int prevRank, bool ult,
        int seconds, int prevSeconds, bool expected)
        => Assert.Equal(expected, SkillHud.ShouldFlash(rank, prevRank, ult, seconds, prevSeconds));

    [Theory]
    [InlineData(0, 100, 0)]
    [InlineData(50, 100, 50)]
    [InlineData(99, 100, 99)]
    [InlineData(100, 100, 100)]
    [InlineData(250, 100, 100)]  // clamped
    [InlineData(-10, 100, 0)]
    [InlineData(50, 0, 0)]       // no requirement: empty bar, no divide-by-zero
    [InlineData(50, -5, 0)]
    public void Percent_ClampsAndHandlesMissingRequirement(int xp, int required, int expected)
        => Assert.Equal(expected, SkillHud.Percent(xp, required));

    [Fact]
    public void AnchorsAreIndependentPerPlayerAndLastSelectionWins()
    {
        var player = new WCS2.Core.PlayerSession { WeeklyHudPosition = 3 };
        var other = new WCS2.Core.PlayerSession();
        player.CycleSkillPosition(true);
        Assert.Equal(1, player.SkillHudPosition);
        player.CycleSkillPosition(true);
        Assert.Equal(2, player.SkillHudPosition);
        Assert.Equal(0, player.WeeklyHudPosition);
        Assert.Equal(0, other.SkillHudPosition);
        player.WeeklyHudPosition = 2;
        player.CycleWeeklyPosition();
        Assert.Equal(3, player.WeeklyHudPosition);
        Assert.Equal(0, player.SkillHudPosition);
        player.CycleSkillPosition(false);
        player.CycleSkillPosition(false);
        Assert.Equal(3, player.SkillHudPosition);
        player.CycleSkillPosition(false);
        Assert.Equal(0, player.SkillHudPosition);
    }

    [Fact]
    public void SkillHud_IdleLifecycleIsSafeWithoutLayoutEntity()
    {
        var hud = new SkillHud();
        var player = Uninit<CCSPlayerController>();
        Assert.False(hud.Ready);
        hud.Draw(player, null, pawnAlive: false);                       // no layout: draws nothing
        hud.Draw(player, null, pawnAlive: false, hideToasts: true, shield: 50);
        hud.OnSkillTriggered(1, "race", "skill");     // bar not shown: no pulse recorded
        hud.Forget(1);
        hud.ClearToasts();
        hud.Reset();
        hud.Dispose();
        hud.Dispose();                                // idempotent
        Assert.False(hud.Ready);
    }

    // --- Panorama spend/list helpers ---

    [Theory]
    [InlineData(3, 10, 8, "Max")]        // maxed wins over points
    [InlineData(0, 10, 8, "Max")]
    [InlineData(3, 4, 0, "Lvl 8")]       // level gate wins over points
    [InlineData(0, 4, 0, "Lvl 8")]
    [InlineData(0, 10, 0, "No Points")]
    [InlineData(-1, 10, 0, "No Points")]
    [InlineData(1, 10, 0, "+ 1")]
    [InlineData(2, 8, 7, "+ 1")]
    public void ActionLabel_PrecedenceMaxThenLevelThenPoints(int points, int level, int rank, string expected)
    {
        var skill = new SkillDefinition { Key = "s", MaxLevel = 8, RequiredLevel = 8 };
        Assert.Equal(expected, PanoramaMenus.ActionLabel(points, level, rank, skill));
    }

    [Theory]
    [InlineData("spAdd0", 0, 4, 0)]
    [InlineData("spAdd3", 0, 4, 3)]
    [InlineData("spAdd0", 1, 5, 4)]
    [InlineData("spAdd1", 1, 5, -1)]   // past the last skill
    [InlineData("spAdd4", 0, 8, -1)]   // only four rows exist
    [InlineData("spAdd0", 2, 5, -1)]   // page beyond the skill count
    [InlineData("spAdd0", -1, 5, -1)]
    [InlineData("spAdd0", 0, 0, -1)]   // empty race
    [InlineData("spAdd", 0, 4, -1)]
    [InlineData("spAdd00", 0, 4, -1)]
    [InlineData("mainSpend", 0, 4, -1)]
    [InlineData("spAddx", 0, 4, -1)]
    public void SkillIndex_ResolvesOnlyVisibleSpendRows(string button, int page, int count, int expected)
        => Assert.Equal(expected, PanoramaMenus.SkillIndex(button, page, count));

    [Fact]
    public void PanoramaMenus_IdleStateWithoutViews()
    {
        using var hud = new SkillHud();
        using var menus = new PanoramaMenus(hud, null!, null!, null!, NullLogger.Instance, () => { });
        Assert.True(menus.Available(1));
        Assert.False(menus.IsOpen(1));
        Assert.Equal(0, menus.OpenCount);
        Assert.Equal(0, menus.Clicks);
        Assert.False(menus.Previewing(1));
        Assert.False(menus.Ready);
        menus.Tick();          // no views: nothing to refresh
        menus.ResetIfIdle();   // drops the (absent) layout for slot reuse
        menus.Dispose();
        menus.Dispose();
    }

    [Fact]
    public void MenuHealth_FailIsIdempotentAndResetClearsAllSlots()
    {
        var health = new MenuHealth();
        health.Fail(1);
        health.Fail(1);
        health.Fail(2);
        Assert.False(health.Available(1));
        Assert.False(health.Available(2));
        health.Forget(404);
        health.Reset();
        Assert.True(health.Available(1));
        Assert.True(health.Available(2));
    }

    // --- WASD description menu ---

    private static WcsDescriptionWasdMenu WasdMenu()
    {
        var menu = Uninit<WcsDescriptionWasdMenu>();
        SetField(menu, "Title", "Title");
        SetField(menu, "ItemOptions", new List<ItemOption>());
        SetField(menu, "Details", new Dictionary<ItemOption, (string?, string?)>());
        return menu;
    }

    [Fact]
    public void SetDescription_TrimsDetailOnlyAndRemoval()
    {
        var menu = WasdMenu();
        var option = new ItemOption("Opt", DisableOption.None, (_, _) => { });
        menu.SetDescription(option, "  desc  ", "  detail  ");
        Assert.Equal(("desc", "detail"), menu.Details[option]);
        menu.SetDescription(option, null, "only detail");
        Assert.Equal((null, "only detail"), menu.Details[option]);
        menu.SetDescription(option, "   ", "");
        Assert.False(menu.Details.ContainsKey(option));
        menu.SetDescription(option, null, null); // removing twice is fine
        Assert.Empty(menu.Details);
    }

    [Theory]
    [InlineData("E", "E")]
    [InlineData("e", "E")]
    [InlineData("F", "F")]
    [InlineData("f", "F")]
    [InlineData("Q", "F")]    // anything else falls back to Inspect
    [InlineData("", "F")]
    [InlineData(null, "F")]
    public void SetPlayerSelectKey_NormalizesToEOrF(string? key, string expected)
    {
        var menu = WasdMenu();
        menu.SetPlayerSelectKey(key);
        Assert.Equal(expected, GetField(menu, "_wasdMenuSelectKey"));
    }

    [Fact]
    public void TryGetChoiceIndex_ReadsReflectedCursor()
    {
        var menu = WasdMenu();
        var instance = Uninit<WcsDescriptionWasdMenuInstance>();
        SetField(instance, "menu", menu);
        SetField(instance, "CurrentChoiceIndex", 2);
        SetField(instance, "CurrentOffset", 0);
        Assert.True(WcsDescriptionWasdMenuInstance.TryGetChoiceIndex(instance, out int index));
        Assert.Equal(2, index);
    }

    [Fact]
    public void InsertDescription_SplicesAboveFooterAndEncodesHtml()
    {
        string result = WcsDescriptionWasdMenuInstance.InsertDescription(
            "Title<br>\nOption<br>\n[W] Up [S] Down", "Deal <b>10</b> & burn", "Next: +5");
        Assert.StartsWith("Title<br>\nOption<br>\n<font", result);
        Assert.Contains("Deal &lt;b&gt;10&lt;/b&gt; &amp; burn", result);
        Assert.Contains("Next: +5", result);
        Assert.EndsWith("[W] Up [S] Down", result);
        Assert.True(result.IndexOf("Deal", StringComparison.Ordinal)
                    < result.IndexOf("[W]", StringComparison.Ordinal));
    }

    [Fact]
    public void InsertDescription_TruncatesLongLinesAndHandlesMissingFooter()
    {
        string longText = new string('x', 100);
        string result = WcsDescriptionWasdMenuInstance.InsertDescription("no footer here", longText, null);
        Assert.StartsWith("no footer here<font", result);
        Assert.Contains(new string('x', 69) + "...", result);
        Assert.DoesNotContain(new string('x', 73), result);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "  ")]
    [InlineData("   ", null)]
    public void InsertDescription_EmptyTextLeavesDisplayUnchanged(string? description, string? detail)
        => Assert.Equal("a<br>\nfooter",
            WcsDescriptionWasdMenuInstance.InsertDescription("a<br>\nfooter", description, detail));

    [Fact]
    public void InsertDescription_DetailOnlyUsesPreviewColor()
    {
        string result = WcsDescriptionWasdMenuInstance.InsertDescription("a<br>\r\nfooter", null, "Lvl 2: +5");
        Assert.Contains("#88ff88", result);
        Assert.DoesNotContain("#b8d8f8", result);
        Assert.EndsWith("footer", result);
    }

    // --- Panorama list paging & menu preference labels ---

    [Fact]
    public void PanoramaList_DisplayAndDisplayAtPageFromFirstItem()
    {
        var list = Uninit<PanoramaList>();
        PanoramaList? shown = null;
        SetField(list, "show", new Action<CCSPlayerController, PanoramaList>((_, panel) => shown = panel));
        SetField(list, "Title", "List");
        SetField(list, "ItemOptions", new List<ItemOption>());
        var player = Uninit<CCSPlayerController>();
        list.Display(player, 30);
        Assert.Same(list, shown);
        list.DisplayAt(player, PanoramaList.Rows * 2 + 1, 30);
        Assert.Equal(2, list.Page);
        list.DisplayAt(player, 0, 30);
        Assert.Equal(0, list.Page);
    }

    [Theory]
    [InlineData("wasd", "WASD")]
    [InlineData("html", "HTML")]
    [InlineData("console", "Console")]
    [InlineData("chat", "Chat")]
    [InlineData("infobox", "Infobox")]
    [InlineData("off", "Off")]
    [InlineData("custom", "custom")] // unknown labels pass through
    public void MenuPreference_LabelMapsKnownStyles(string value, string expected)
        => Assert.Equal(expected, MenuPreference.Label(value));

    [Theory]
    [InlineData(null, "html")]
    [InlineData("", "html")]
    [InlineData("garbage", "html")]
    [InlineData("console", "wasd")]
    public void MenuPreference_CycleFromUnknownStartsAtHtml(string? stored, string expected)
        => Assert.Equal(expected, MenuPreference.Cycle(stored));
}
