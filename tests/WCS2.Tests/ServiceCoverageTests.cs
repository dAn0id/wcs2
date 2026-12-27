using System.Drawing;
using System.Numerics;
using System.Text.Json;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Xunit;
using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace WCS2.Tests;

// Behavior/guard coverage for services whose live paths need native CS2 objects:
// pure normalization/geometry, null-player guards, and PrimitiveScenario-driven
// SkillHelpers/SkillWorld logic.
public sealed class WeaponServiceCoverageTests
{
    private readonly WeaponService _weapons = new();

    [Theory]
    [InlineData("ak47", "weapon_ak47")]
    [InlineData(" AK47 ", "weapon_ak47")]
    [InlineData("weapon_ak47", "weapon_ak47")]
    [InlineData("item_kevlar", "item_kevlar")]
    [InlineData("scout", "weapon_ssg08")]
    [InlineData("weapon_scout", "weapon_ssg08")]
    [InlineData("sg552", "weapon_sg556")]
    [InlineData("m3", "weapon_nova")]
    [InlineData("tmp", "weapon_mp9")]
    [InlineData("galil", "weapon_galilar")]
    [InlineData("mp5navy", "weapon_mp5sd")]
    [InlineData("p228", "weapon_p250")]
    [InlineData("usp", "weapon_usp_silencer")]
    [InlineData("knife_t", "weapon_knife")]
    [InlineData("hegrenade_projectile", "weapon_hegrenade")]
    [InlineData("flashbang_projectile", "weapon_flashbang")]
    [InlineData("smokegrenade_projectile", "weapon_smokegrenade")]
    [InlineData("molotov_projectile", "weapon_molotov")]
    [InlineData("inferno", "weapon_molotov")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void NormalizeWeaponNameMapsLegacyAliasesAndPrefixes(string input, string expected)
        => Assert.Equal(expected, _weapons.NormalizeWeaponName(input));

    [Fact]
    public void NormalizeWeaponNameNullIsEmpty()
        => Assert.Equal(string.Empty, _weapons.NormalizeWeaponName(null!));

    [Theory]
    [InlineData("weapon_knife", true)]
    [InlineData("weapon_knife_karambit", true)]
    [InlineData("weapon_bayonet", true)]
    [InlineData("KNIFE", true)]
    [InlineData("weapon_ak47", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsKnifeNameDetection(string? name, bool expected)
        => Assert.Equal(expected, WeaponService.IsKnifeName(name));

    [Fact]
    public void NullPlayerGuardsAreNoOps()
    {
        _weapons.GiveWeapon(null!, "ak47");
        _weapons.StripWeapons(null!);
        _weapons.StripWeapons(null!, keepKnife: false, keepC4: false);
        _weapons.StripSlotWeapons(null!, stripPrimary: false, stripSecondary: false);
        _weapons.StripSlotWeapons(null!, stripPrimary: true, stripSecondary: true);
        _weapons.DropWeapon(null!);
        _weapons.DropWeapon(null!, primaryOnly: true);
        _weapons.SetClipAndAmmo(null!, "active", clip: 10, reserve: 20);
        _weapons.ApplyClipMultiplier(null!, "both", 1.5f);
        _weapons.ApplyClipMultiplier(null!, "primary", 1.0f);
        _weapons.ApplyClipMultiplier(null!, "secondary", float.NaN);
        _weapons.RestoreWeapons(null!, new[] { "ak47", "knife", "c4" });
        _weapons.ClearRestrictions(null!);
        Assert.True(_weapons.IsWeaponAllowed(null!, "ak47"));
        Assert.False(_weapons.HasAnyRestrictions);
        Assert.False(_weapons.HasRestrictions(1));
        _weapons.ClearRestrictionsBySlot(1);
        _weapons.ClearAllRestrictions();
        Assert.False(_weapons.HasAnyRestrictions);
    }

    [Fact]
    public void ClipHelpersRejectNullWeapon()
    {
        Assert.Equal(0, WeaponService.GetBaseMaxClip(null));
        WeaponService.BoostWeaponClip(null, 1.5f);
    }
}

public sealed class TeleportServiceCoverageTests
{
    private static TeleportService Service() => new(
        new WeaponService(), new Source2TraceEngine(NullLogger.Instance), new Random(1));

    [Fact]
    public void NullPlayerGuardsReturnFailure()
    {
        var teleport = Service();
        Assert.Null(teleport.GetCrosshairPoint(null!));
        Assert.False(teleport.HasLineOfSight(null!, new Vector(1, 2, 3)));
        Assert.False(teleport.TeleportToCrosshair(null!));
        Assert.False(teleport.TeleportSafe(null!, new Vector(1, 2, 3)));
        Assert.False(teleport.RespawnPlayer(null!));
        teleport.MarkUnloaded();
        Assert.False(teleport.RespawnPlayer(null!, new Vector(0, 0, 0), new[] { "ak47" }));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(1f, true)]
    [InlineData(float.NaN, false)]
    [InlineData(float.PositiveInfinity, false)]
    public void IsFiniteVecChecksComponents(float? x, bool expected)
        => Assert.Equal(expected, TeleportService.IsFiniteVec(x == null ? null : new Vector(x.Value, 0, 0)));

    [Fact]
    public void IsFiniteAnglesChecksComponents()
    {
        Assert.False(TeleportService.IsFiniteAngles(null));
        Assert.True(TeleportService.IsFiniteAngles(new QAngle(0, 90, 0)));
        Assert.False(TeleportService.IsFiniteAngles(new QAngle(0, float.NaN, 0)));
    }

    [Fact]
    public void SurfaceAdjustedOriginBySurfaceKind()
    {
        var hit = new Vector3(100, 0, 50);
        // No hit: drop half the hull below the aim point.
        Assert.Equal(new Vector3(100, 0, 14),
            TeleportService.ComputeSurfaceAdjustedOrigin(hit, Vector3.Zero, didHit: false, hullHeight: 72f));
        // Floor: just above the surface.
        Assert.Equal(new Vector3(100, 0, 52),
            TeleportService.ComputeSurfaceAdjustedOrigin(hit, Vector3.UnitZ, didHit: true, hullHeight: 72f));
        // Ceiling: whole hull below the surface.
        Assert.Equal(new Vector3(100, 0, -26),
            TeleportService.ComputeSurfaceAdjustedOrigin(hit, -Vector3.UnitZ, didHit: true, hullHeight: 72f));
        // Wall: pushed out by half-width + margin, dropped to feet level.
        var wall = TeleportService.ComputeSurfaceAdjustedOrigin(hit, Vector3.UnitX, didHit: true, hullHeight: 72f);
        Assert.Equal(122f, wall.X, 3);
        Assert.Equal(50f - 72f * 0.45f, wall.Z, 3);
        // Degenerate normal: no horizontal push, still drops to feet level.
        var degenerate = TeleportService.ComputeSurfaceAdjustedOrigin(hit, Vector3.Zero, didHit: true, hullHeight: 72f);
        Assert.Equal(100f, degenerate.X, 3);
    }

    [Theory]
    [InlineData(0f, 0f, 1f, 0f, 0f)]
    [InlineData(0f, 90f, 0f, 1f, 0f)]
    [InlineData(0f, 180f, -1f, 0f, 0f)]
    [InlineData(90f, 0f, 0f, 0f, -1f)]
    [InlineData(-90f, 0f, 0f, 0f, 1f)]
    public void AimDirectionFromSourceAngles(float pitch, float yaw, float x, float y, float z)
    {
        var dir = TeleportService.GetAimDirection(new QAngle(pitch, yaw, 0));
        Assert.Equal(x, dir.X, 4);
        Assert.Equal(y, dir.Y, 4);
        Assert.Equal(z, dir.Z, 4);
        Assert.Equal(1f, dir.Length(), 4);
    }
}

public sealed class DamageNumbersCoverageTests
{
    [Theory]
    [InlineData(18f, 115f, 0f)]
    [InlineData(-72f, 0f, 115f)]
    [InlineData(108f, 0f, -115f)]
    public void HealingOffsetAimsAboveViewAxis(float pitch, float forward, float up)
    {
        var offset = DamageNumbers.HealingOffset(pitch);
        Assert.Equal(forward, offset.Forward, 3);
        Assert.Equal(up, offset.Up, 3);
    }

    [Fact]
    public void ToggleIsPerSteamIdAndClearKeepsOptOut()
    {
        var numbers = new DamageNumbers();
        Assert.False(numbers.Toggle(100, 1));
        Assert.True(numbers.Visible(200));
        numbers.Clear(1);
        numbers.Tick(enabled: true);
        numbers.Tick(enabled: false);
        numbers.Filter(null!);
        Assert.False(numbers.Visible(100));
        Assert.True(numbers.Toggle(100, 1));
        Assert.True(numbers.Visible(100));
    }

    [Fact]
    public void NonPositiveAmountsAndNullPlayersDrawNothing()
    {
        var numbers = new DamageNumbers();
        numbers.Healing(null!, 0, 100f, NullLogger.Instance);
        numbers.Healing(null!, -5, 100f, NullLogger.Instance);
        numbers.ShowHit(null, null, 10, 100f, NullLogger.Instance);
        numbers.ShowHit(null, null, 0, 100f, NullLogger.Instance);
        numbers.ShowHit(null, null, -1, 100f, NullLogger.Instance, shield: true);
        numbers.Clear();
    }
}

public sealed class BotRaceServiceCoverageTests
{
    private static BotRaceService Service(WcsConfig config)
    {
        var registry = new RaceRegistry(NullLogger.Instance);
        var progression = new ProgressionService(null!, config, registry, null!, null!, NullLogger.Instance);
        return new BotRaceService(config, registry, progression, new Random(1));
    }

    [Fact]
    public void AbilityTriggerNoOpsWithoutEngineOrChance()
    {
        var bots = Service(new WcsConfig { BotAbilityChance = 0.5f });
        bots.TryTriggerBotAbilities(); // no engine bound

        var scenario = new PrimitiveScenario();
        bots.BindEngine(scenario.Record<ISkillExecutionEngine>());
        bots.UpdateConfig(new WcsConfig { BotAbilityChance = 0f });
        bots.TryTriggerBotAbilities();
        bots.UpdateConfig(new WcsConfig { BotAbilityChance = float.NaN });
        bots.TryTriggerBotAbilities();
        bots.UpdateConfig(new WcsConfig { BotAbilityChance = -1f });
        bots.TryTriggerBotAbilities();
        bots.OnRoundStart();
        bots.OnRoundStart();
        Assert.Empty(scenario.Calls);
    }

    [Fact]
    public void FilterExcludedRacesEdgeCases()
    {
        Assert.Empty(BotRaceService.FilterExcludedRaces(
            Array.Empty<RaceDefinition>(), new[] { "x" }));
        var races = new[] { new RaceDefinition { Key = "a" }, new RaceDefinition { Key = "b" } };
        Assert.Equal(new[] { "b" }, BotRaceService.FilterExcludedRaces(races, new[] { "a", "A", " a " })
            .Select(r => r.Key));
    }
}

public sealed class WorkshopDownloadsCoverageTests
{
    [Theory]
    [InlineData("mm_addon_mount_download false", "0", "mm_addon_mount_download 1")]
    [InlineData("mm_addon_mount_download \"false\" // keep", "0", "mm_addon_mount_download \"1\" // keep")]
    [InlineData("\tmm_addon_mount_download\t0", "0", "\tmm_addon_mount_download\t1")]
    [InlineData("MM_ADDON_MOUNT_DOWNLOAD TRUE", "1", "MM_ADDON_MOUNT_DOWNLOAD TRUE")]
    [InlineData("mm_addon_mount_download 1 // on", "1", "mm_addon_mount_download 1 // on")]
    public void InspectReportsAndFixesSetting(string input, string status, string updated)
    {
        var result = WorkshopDownloads.Inspect(input);
        Assert.Equal(status, result.Status);
        Assert.Equal(updated, result.Updated);
    }

    [Fact]
    public void InspectMissingKeyAppendsWithMatchingNewlines()
    {
        Assert.Equal(("missing", "mm_addon_mount_download 1\n"), WorkshopDownloads.Inspect(""));
        Assert.Equal("other 1\r\nmm_addon_mount_download 1\r\n",
            WorkshopDownloads.Inspect("other 1\r\n").Updated);
        // A commented-out setting does not count as configured.
        var commented = WorkshopDownloads.Inspect("// mm_addon_mount_download 0\n");
        Assert.Equal("missing", commented.Status);
        Assert.EndsWith("mm_addon_mount_download 1\n", commented.Updated);
    }

    [Fact]
    public void InspectDuplicateSettingThrows()
        => Assert.Throws<InvalidDataException>(() => WorkshopDownloads.Inspect(
            "mm_addon_mount_download 1\nmm_addon_mount_download 0\n"));

    [Fact]
    public void ConfigureMissingKeyCheckDoesNotWriteAndFixAppends()
    {
        string game = Directory.CreateTempSubdirectory("wcs-workshop-").FullName;
        try
        {
            string dir = Directory.CreateDirectory(
                Path.Combine(game, "cfg", "multiaddonmanager")).FullName;
            string path = Path.Combine(dir, "multiaddonmanager.cfg");
            File.WriteAllText(path, "mm_extra_addons 1\n");
            Assert.Equal("missing", WorkshopDownloads.Configure(game, fix: false));
            Assert.Equal("mm_extra_addons 1\n", File.ReadAllText(path));
            Assert.Equal("1", WorkshopDownloads.Configure(game, fix: true));
            Assert.Equal("mm_extra_addons 1\nmm_addon_mount_download 1\n", File.ReadAllText(path));
        }
        finally { Directory.Delete(game, true); }
    }

    [Theory]
    [InlineData("a/b/c", true)]
    [InlineData("workshop/123/de-example", true)]
    [InlineData("a//b", false)]
    [InlineData("a/", false)]
    [InlineData("/a", false)]
    [InlineData("a b", false)]
    [InlineData("de_dust2;quit", false)]
    public void ValidMapPaths(string map, bool expected)
        => Assert.Equal(expected, WorkshopDownloads.ValidMap(map));

    [Theory]
    [InlineData("de_dust2;quit")]
    [InlineData("")]
    [InlineData("../map")]
    public void ReloadRejectsUnsupportedMapNames(string map)
        => Assert.Equal("Map changed or unsupported name. Reload cancelled.",
            WorkshopDownloads.Reload(map));
}

public sealed class SkillHelpersCoverageTests
{
    private sealed class SpectatorScenario : PrimitiveScenario
    {
        public override CsTeam Team(CCSPlayerController player) => CsTeam.Spectator;
    }

    private sealed class HiddenScenario : PrimitiveScenario
    {
        public override bool IsVisible(CCSPlayerController player) => false;
    }

    private static SkillContext Ctx(PrimitiveScenario s) => new()
    {
        World = s, Services = s, Owner = s.Owner, OwnerSession = s.Session, Race = s.Race,
        Attacker = s.Victim, Victim = s.Victim
    };

    [Theory]
    [InlineData(CsTeam.Terrorist, CsTeam.CounterTerrorist)]
    [InlineData(CsTeam.CounterTerrorist, CsTeam.Terrorist)]
    [InlineData(CsTeam.Spectator, null)]
    [InlineData(CsTeam.None, null)]
    public void EnemyTeamMapping(CsTeam team, CsTeam? expected)
        => Assert.Equal(expected, SkillHelpers.GetEnemyTeam(team));

    [Fact]
    public void EnemyPairRules()
    {
        Assert.True(SkillHelpers.IsEnemyPair(1, CsTeam.Terrorist, 2, CsTeam.CounterTerrorist, ffa: false));
        Assert.False(SkillHelpers.IsEnemyPair(1, CsTeam.Terrorist, 2, CsTeam.Terrorist, ffa: false));
        Assert.True(SkillHelpers.IsEnemyPair(1, CsTeam.Terrorist, 2, CsTeam.Terrorist, ffa: true));
        Assert.False(SkillHelpers.IsEnemyPair(1, CsTeam.Terrorist, 1, CsTeam.CounterTerrorist, ffa: true));
        Assert.False(SkillHelpers.IsEnemyPair(1, CsTeam.Spectator, 2, CsTeam.CounterTerrorist, ffa: true));
        Assert.True(SkillHelpers.IsPlayableTeam(CsTeam.Terrorist));
        Assert.False(SkillHelpers.IsPlayableTeam(CsTeam.Spectator));
    }

    [Fact]
    public void RollChanceAndInclusiveBounds()
    {
        var rng = new Random(7);
        Assert.True(SkillHelpers.RollChance(rng, 100f));
        Assert.True(SkillHelpers.RollChance(rng, 150f));
        Assert.False(SkillHelpers.RollChance(rng, 0f));
        Assert.False(SkillHelpers.RollChance(rng, -5f));
        Assert.Equal(5, SkillHelpers.RollInclusive(rng, 5, 5));
        Assert.Equal(5, SkillHelpers.RollInclusive(rng, 5, 3));
        for (int i = 0; i < 50; i++)
            Assert.InRange(SkillHelpers.RollInclusive(rng, 2, 4), 2, 4);
    }

    [Fact]
    public void ImmunityDefaultsAndExplicitOverride()
    {
        Assert.True(SkillHelpers.DefaultRespectImmunity(SkillTrigger.PlayerUltimate));
        Assert.True(SkillHelpers.DefaultRespectImmunity(SkillTrigger.PlayerAbility));
        Assert.False(SkillHelpers.DefaultRespectImmunity(SkillTrigger.PlayerSpawn));
        Assert.False(SkillHelpers.DefaultRespectImmunity(SkillTrigger.PlayerAttacker));

        var action = new SkillActionConfig();
        Assert.True(SkillHelpers.ShouldRespectImmunity(SkillTrigger.PlayerUltimate, action));
        action.Params["respect_immunity"] = JsonDocument.Parse("false").RootElement;
        Assert.False(SkillHelpers.ShouldRespectImmunity(SkillTrigger.PlayerUltimate, action));
        action.Params["respect_immunity"] = JsonDocument.Parse("1").RootElement;
        Assert.True(SkillHelpers.ShouldRespectImmunity(SkillTrigger.PlayerSpawn, action));

        Assert.True(SkillHelpers.ShouldBlockByUltimateImmunity(true, true, targetIsSelf: false));
        Assert.False(SkillHelpers.ShouldBlockByUltimateImmunity(true, true, targetIsSelf: true));
        Assert.False(SkillHelpers.ShouldBlockByUltimateImmunity(true, true, false, isBeneficialEffect: true));
        Assert.False(SkillHelpers.ShouldBlockByUltimateImmunity(false, true, false));
        Assert.False(SkillHelpers.ShouldBlockByUltimateImmunity(true, false, false));
    }

    [Fact]
    public void WeaponFilterMatching()
    {
        var weapons = new WeaponService();
        Assert.True(SkillHelpers.MatchesWeaponFilter(weapons, Array.Empty<string>(), "weapon_ak47"));
        Assert.False(SkillHelpers.MatchesWeaponFilter(weapons, new[] { "ak47" }, ""));
        Assert.True(SkillHelpers.MatchesWeaponFilter(weapons, new[] { "ak47" }, "weapon_ak47"));
        Assert.True(SkillHelpers.MatchesWeaponFilter(weapons, new[] { "weapon_ak47" }, "ak47"));
        Assert.True(SkillHelpers.MatchesWeaponFilter(weapons, new[] { "scout" }, "weapon_ssg08"));
        Assert.True(SkillHelpers.MatchesWeaponFilter(weapons, new[] { "knife" }, "weapon_knife_karambit"));
        Assert.True(SkillHelpers.MatchesWeaponFilter(weapons, new[] { " ", "deagle" }, "weapon_deagle"));
        Assert.False(SkillHelpers.MatchesWeaponFilter(weapons, new[] { "deagle" }, "weapon_ak47"));
    }

    [Theory]
    [InlineData("weapon_knife", true, false)]
    [InlineData("bayonet", true, false)]
    [InlineData("melee", true, false)]
    [InlineData("weapon_molotov", false, true)]
    [InlineData("incgrenade", false, true)]
    [InlineData("weapon_hegrenade", false, false)]
    [InlineData("", false, false)]
    public void KnifeAndFireGrenadeClassification(string weapon, bool knife, bool fire)
    {
        Assert.Equal(knife, SkillHelpers.IsKnifeWeapon(weapon));
        Assert.Equal(fire, SkillHelpers.IsFireGrenade(weapon));
    }

    [Fact]
    public void ReadColorArrayScalarAndFallback()
    {
        var fallback = Color.FromArgb(9, 10, 20, 30);
        var action = new SkillActionConfig();
        Assert.Equal(fallback, SkillHelpers.ReadColor(action, "color", fallback));

        action.Params["color"] = JsonDocument.Parse("[300,-5,128]").RootElement;
        Assert.Equal(Color.FromArgb(255, 255, 0, 128), SkillHelpers.ReadColor(action, "color", fallback));

        action.Params["color"] = JsonDocument.Parse("[1,2,3,4]").RootElement;
        Assert.Equal(Color.FromArgb(4, 1, 2, 3), SkillHelpers.ReadColor(action, "color", fallback));

        // Short array falls through to scalar level values.
        action.Params["color"] = JsonDocument.Parse("[1,2]").RootElement;
        action.LevelValues["r"] = new List<double> { 10 };
        action.LevelValues["g"] = new List<double> { 500 };
        Assert.Equal(Color.FromArgb(9, 10, 255, 30), SkillHelpers.ReadColor(action, "color", fallback));
    }

    [Fact]
    public void FormatMessagePlaceholdersAndCascade()
    {
        var s = new PrimitiveScenario();
        Assert.Equal(string.Empty, SkillHelpers.FormatMessage("", Ctx(s)));
        Assert.Equal("plain", SkillHelpers.FormatMessage("plain", Ctx(s)));
        Assert.Equal("Player1 hit Player2 for 40",
            SkillHelpers.FormatMessage("{owner} hit {victim} for {damage}", Ctx(s), damage: "40"));
        // Unset numeric tokens cascade to the primary value.
        Assert.Equal("7/7/7", SkillHelpers.FormatMessageNames("{value}/{pct}/{amount}", "o", value: "7"));
        Assert.Equal("o/a/v//x/x",
            SkillHelpers.FormatMessageNames("{owner}/{attacker}/{victim}/{count}/{extra}/{duration}",
                "o", "a", "v", extra: "x"));
        Assert.Equal("o/o/", SkillHelpers.FormatMessageNames("{owner}/{attacker}/{victim}", "o"));
    }

    [Fact]
    public void HasKeyChecksParamsAndLevelValues()
    {
        var action = new SkillActionConfig();
        Assert.False(SkillHelpers.HasKey(action, "amount"));
        action.LevelValues["amount"] = new List<double> { 1 };
        Assert.True(SkillHelpers.HasKey(action, "amount"));
        action.Params["mode"] = JsonDocument.Parse("\"x\"").RootElement;
        Assert.True(SkillHelpers.HasKey(action, "mode"));
    }

    [Fact]
    public void TrackDebuffAccumulatesKeysPerPlayer()
    {
        var s = new PrimitiveScenario();
        SkillHelpers.TrackDebuff(s.State, s.Owner, "freeze");
        SkillHelpers.TrackDebuff(s.State, s.Owner, "slow");
        var keys = Assert.IsType<HashSet<string>>(s.Data[(1, "wcs2.cleanse_guards")]);
        Assert.Equal(new[] { "freeze", "slow" }, keys.Order());
    }

    [Fact]
    public void ResolveTargetsGroupSelectors()
    {
        var s = new PrimitiveScenario();
        var ctx = Ctx(s);
        Assert.Equal(2, SkillHelpers.ResolveTargets(ctx, "nearby_teammates").Count);
        Assert.Equal(2, SkillHelpers.ResolveTargets(ctx, "all_allies").Count);
        Assert.Equal(2, SkillHelpers.ResolveTargets(ctx, "nearby_enemies").Count);
        Assert.Equal(2, SkillHelpers.ResolveTargets(ctx, "all").Count);
        Assert.Equal(new[] { s.Owner }, SkillHelpers.ResolveTargets(ctx, "self"));
        Assert.Equal(new[] { s.Owner }, SkillHelpers.ResolveTargets(ctx, ""));
        Assert.Equal(new[] { s.Victim }, SkillHelpers.ResolveTargets(ctx, "victim"));
        Assert.Equal(new[] { s.Owner }, SkillHelpers.ResolveTargets(ctx, "unknown_selector"));
    }

    [Fact]
    public void ResolveTargetsNearbyEnemiesInFreeForAll()
    {
        var s = new PrimitiveScenario { FreeForAll = true };
        Assert.Equal(2, SkillHelpers.ResolveTargets(Ctx(s), "nearby_enemies").Count);
    }

    [Fact]
    public void ResolveTargetsDeadOrSpectatorOwner()
    {
        var dead = new PrimitiveScenario { Dead = true };
        Assert.Empty(SkillHelpers.ResolveTargets(Ctx(dead), "nearby_teammates"));
        Assert.Empty(SkillHelpers.ResolveTargets(Ctx(dead), "self"));

        var spectator = new SpectatorScenario();
        Assert.Empty(SkillHelpers.ResolveTargets(Ctx(spectator), "nearby_teammates"));
        Assert.Empty(SkillHelpers.ResolveTargets(Ctx(spectator), "all_teammates"));
        Assert.Empty(SkillHelpers.ResolveTargets(Ctx(spectator), "nearby_enemies"));
    }

    [Fact]
    public void FollowFxPulsesThenCancelsOnExpiry()
    {
        var s = new PrimitiveScenario();
        SkillHelpers.FollowFx(s, s, s.Owner, SkillFx.Haste, duration: 5f);
        Assert.Single(s.Invocations("PlaySkillFx"));
        var pulse = s.TimerFor("visual_Haste");
        pulse(); // stationary: micro-movement skip
        Assert.Single(s.Invocations("PlaySkillFx"));
        s.Now += 6f;
        pulse();
        Assert.Single(s.Invocations("CancelPlayerTimersBySlot"));
    }

    [Fact]
    public void FollowFxCancelsForMissingStatusFlags()
    {
        var frozen = new PrimitiveScenario();
        SkillHelpers.FollowFx(frozen, frozen, frozen.Owner, SkillFx.Frozen, duration: 5f);
        Assert.Empty(frozen.Invocations("PlaySkillFx"));
        Assert.Single(frozen.Invocations("CancelPlayerTimersBySlot"));

        var frozenActive = new PrimitiveScenario();
        frozenActive.Data[(1, SkillStateKeys.IsFrozen)] = true;
        SkillHelpers.FollowFx(frozenActive, frozenActive, frozenActive.Owner, SkillFx.Frozen, duration: 5f);
        Assert.Single(frozenActive.Invocations("PlaySkillFx"));

        var lift = new PrimitiveScenario();
        SkillHelpers.FollowFx(lift, lift, lift.Owner, SkillFx.Lift, duration: 5f);
        Assert.Empty(lift.Invocations("PlaySkillFx"));
        Assert.Single(lift.Invocations("CancelPlayerTimersBySlot"));
    }

    [Fact]
    public void FollowFxGuardAndHiddenSkipWithoutCancelling()
    {
        var guard = new PrimitiveScenario();
        SkillHelpers.FollowFx(guard, guard, guard.Owner, SkillFx.Guard, duration: 5f);
        Assert.Empty(guard.Invocations("PlaySkillFx"));
        Assert.Empty(guard.Invocations("CancelPlayerTimersBySlot"));

        var hidden = new HiddenScenario();
        SkillHelpers.FollowFx(hidden, hidden, hidden.Owner, SkillFx.Haste, duration: 5f);
        Assert.Empty(hidden.Invocations("PlaySkillFx"));
        Assert.Empty(hidden.Invocations("CancelPlayerTimersBySlot"));
    }

    [Fact]
    public void FollowFxCancelsWhenPlayerDisconnects()
    {
        var s = new PrimitiveScenario();
        SkillHelpers.FollowFx(s, s, s.Owner, SkillFx.Haste, duration: 5f);
        var pulse = s.TimerFor("visual_Haste");
        s.Disconnected = true;
        pulse();
        Assert.Single(s.Invocations("CancelPlayerTimersBySlot"));
    }

    [Fact]
    public void RoundTrackerLifecycle()
    {
        var tracker = new RoundTracker();
        int first = tracker.CurrentRoundId;
        tracker.MarkPendingRespawn(3);
        Assert.True(tracker.IsPendingRespawn(3));
        tracker.ClearPendingRespawn(3);
        Assert.False(tracker.IsPendingRespawn(3));
        tracker.MarkPendingRespawn(4);
        tracker.MarkRoundEnd();
        Assert.False(tracker.IsRoundActive);
        Assert.False(tracker.IsPendingRespawn(4));
        tracker.MarkRoundStart();
        Assert.True(tracker.IsRoundActive);
        Assert.True(tracker.CurrentRoundId > first);
    }

    [Fact]
    public void EvasionHistoryKeyedBySteamIdWithBotFallback()
    {
        var history = new EvasionHistory();
        var human = new PlayerSession { SteamId = 999, Slot = 3 };
        history.Record(null!, human, 4);
        Assert.Equal(4, history.ConsumeOrRead(null!, human));
        Assert.Equal(0, history.ConsumeOrRead(null!, human));

        var bot = new PlayerSession { SteamId = 0, Slot = 2 };
        history.Record(null!, bot, 2);
        history.Clear(null!, bot);
        Assert.Equal(0, history.ConsumeOrRead(null!, bot));

        history.Record(null!, null, 1);
        Assert.Equal(0, history.ConsumeOrRead(null!, null));
    }

    [Fact]
    public void NullPlayerValidationHelpers()
    {
        Assert.False(SkillHelpers.IsValidPlayer(null));
        Assert.False(SkillHelpers.IsAlive(null));
        Assert.Null(SkillHelpers.GetAlivePawn(null));
        Assert.Null(SkillHelpers.GetAnyPawn(null));
        Assert.Null(SkillHelpers.CloneOrigin(null));
        Assert.Null(SkillHelpers.CloneEyePosition(null));
        Assert.Equal(0, SkillHelpers.GetCash(null));
    }
}

public sealed class SkillWorldCoverageTests
{
    [Fact]
    public void BaseWorldNullGuards()
    {
        var world = new SkillWorld();
        Assert.False(world.IsAlive(null));
        Assert.False(world.IsValidPlayer(null));
        Assert.Null(world.CloneOrigin(null));
        Assert.Equal(0, world.GetCash(null));
        Assert.Null(world.GetAlivePawn(null));
        Assert.False(world.TryLivePawn(null, out _));
        Assert.Null(world.Origin(null));
    }

    [Fact]
    public void HitTypeWithoutDamageInfoIsZero()
    {
        var s = new PrimitiveScenario();
        var ctx = new SkillContext
        {
            World = s, Services = s, Owner = s.Owner, OwnerSession = s.Session, Race = s.Race
        };
        Assert.Equal(0, (int)new SkillWorld().HitType(ctx));
    }

    [Fact]
    public void ImmunityFeedbackPrintsAndPlaysEffectAtTarget()
    {
        var s = new PrimitiveScenario();
        s.ImmunityFeedback(s, s.Owner, "immune!");
        Assert.Single(s.Invocations("PrintChat"));
        var fx = Assert.Single(s.Invocations("PlaySkillFx"));
        Assert.Equal(SkillFx.Immune, fx[0]);

        var noOrigin = new PrimitiveScenario();
        noOrigin.ImmunityFeedback(noOrigin, null!, "immune!");
        Assert.Single(noOrigin.Invocations("PrintChat"));
        Assert.Empty(noOrigin.Invocations("PlaySkillFx"));
    }

    [Fact]
    public void UltimateImmuneRequiresValidPlayer()
    {
        var s = new PrimitiveScenario { Immune = true };
        Assert.True(s.IsUltimateImmune(s, s.Owner));
        s.Disconnected = true;
        Assert.False(s.IsUltimateImmune(s, s.Owner));
        var notImmune = new PrimitiveScenario();
        Assert.False(notImmune.IsUltimateImmune(notImmune, notImmune.Owner));
    }
}
