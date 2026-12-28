using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// WeaponService orchestration cores behind the native player wrappers:
// strip/re-grant sequencing, primary-only drop, ammo target resolution,
// clip-multiplier routing and restore ordering, with recording fakes for
// the native inventory mutations.
public sealed class WeaponServiceCoreTests
{
    private static readonly string?[] Inventory =
        { "weapon_knife", "weapon_ak47", "weapon_deagle", "weapon_c4", null, "weapon_hegrenade" };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutAutoDeploy_RestoresOriginalFlagEvenWhenGrantFails(bool initial)
    {
        bool disabled = initial;
        WeaponService.WithoutAutoDeploy(ref disabled, () => Assert.True(disabled));
        Assert.Equal(initial, disabled);
        Assert.Throws<InvalidOperationException>(() =>
            WeaponService.WithoutAutoDeploy(ref disabled, () => throw new InvalidOperationException()));
        Assert.Equal(initial, disabled);
    }

    [Fact]
    public void ExecuteGive_GrantsNormalizedNameOnlyWhenAllowed()
    {
        var weapons = new WeaponService();
        var given = new List<string>();
        Assert.True(weapons.ExecuteGive(1, "scout", given.Add));
        Assert.Equal(new[] { "weapon_ssg08" }, given);

        weapons.RestrictWeaponsBySlot(1, new[] { "ssg08" });
        Assert.False(weapons.ExecuteGive(1, "scout", given.Add));
        Assert.False(weapons.ExecuteGive(1, "  ", given.Add));
        Assert.Equal(new[] { "weapon_ssg08" }, given);
    }

    [Fact]
    public void ExecuteStripWeapons_RemovesNonKeptAndRegrantsLostKnifeAndC4()
    {
        var removed = new List<string>();
        var given = new List<string>();
        bool removeAll = false;
        // Stripping cleared knife and C4 as a side effect: both come back.
        WeaponService.ExecuteStripWeapons(Inventory, keepKnife: true, keepC4: true,
            removeAll: () => removeAll = true,
            removeByName: removed.Add,
            namesAfter: () => new string?[] { "weapon_deagle" },
            give: given.Add);
        Assert.False(removeAll);
        Assert.Equal(new[] { "weapon_ak47", "weapon_deagle", "weapon_hegrenade" }, removed);
        Assert.Equal(new[] { "weapon_knife", "weapon_c4" }, given);
    }

    [Fact]
    public void ExecuteStripWeapons_KeepsSurvivingKnifeAndC4WithoutRegrant()
    {
        var given = new List<string>();
        WeaponService.ExecuteStripWeapons(Inventory, keepKnife: true, keepC4: true,
            removeAll: () => Assert.Fail("must not remove all"),
            removeByName: _ => { },
            namesAfter: () => new string?[] { "weapon_knife_t", "weapon_c4" },
            give: given.Add);
        Assert.Empty(given);
    }

    [Fact]
    public void ExecuteStripWeapons_C4NotRegrantedWhenPlayerNeverHadIt()
    {
        var given = new List<string>();
        WeaponService.ExecuteStripWeapons(
            new string?[] { "weapon_knife", "weapon_ak47" }, keepKnife: true, keepC4: true,
            removeAll: () => Assert.Fail("must not remove all"),
            removeByName: _ => { },
            namesAfter: () => Array.Empty<string?>(),
            give: given.Add);
        // Knife is re-granted (it was kept but lost), C4 is not invented.
        Assert.Equal(new[] { "weapon_knife" }, given);
    }

    [Fact]
    public void ExecuteStripWeapons_KeepNeitherRemovesAllAndSkipsRegrantCheck()
    {
        bool removeAll = false;
        WeaponService.ExecuteStripWeapons(Inventory, keepKnife: false, keepC4: false,
            removeAll: () => removeAll = true,
            removeByName: _ => Assert.Fail("full strip removes by name"),
            namesAfter: () => throw new InvalidOperationException("must not re-check inventory"),
            give: _ => Assert.Fail("must not re-grant"));
        Assert.True(removeAll);
    }

    [Fact]
    public void ExecuteStripSlots_RemovesOnlyRequestedClassesInOrder()
    {
        var removed = new List<string>();
        int count = WeaponService.ExecuteStripSlots(Inventory,
            stripPrimary: true, stripSecondary: false, removed.Add);
        Assert.Equal(1, count);
        Assert.Equal(new[] { "weapon_ak47" }, removed);

        removed.Clear();
        count = WeaponService.ExecuteStripSlots(Inventory,
            stripPrimary: false, stripSecondary: true, removed.Add);
        Assert.Equal(1, count);
        Assert.Equal(new[] { "weapon_deagle" }, removed);

        removed.Clear();
        count = WeaponService.ExecuteStripSlots(Inventory,
            stripPrimary: false, stripSecondary: false, removed.Add);
        Assert.Equal(0, count);
        Assert.Empty(removed);
    }

    [Fact]
    public void ExecuteDropPrimary_EquipsBeforeDroppingOnlyWhenNeeded()
    {
        var calls = new List<string>();
        Assert.True(WeaponService.ExecuteDropPrimary(1, equipPrimary: true,
            equip: () => calls.Add("equip"), drop: () => calls.Add("drop")));
        Assert.Equal(new[] { "equip", "drop" }, calls);

        calls.Clear();
        Assert.True(WeaponService.ExecuteDropPrimary(1, equipPrimary: false,
            equip: () => calls.Add("equip"), drop: () => calls.Add("drop")));
        Assert.Equal(new[] { "drop" }, calls);
    }

    [Fact]
    public void ExecuteDropPrimary_WithoutPrimaryDropsNothing()
    {
        Assert.False(WeaponService.ExecuteDropPrimary(-1, equipPrimary: true,
            equip: () => Assert.Fail("must not equip"),
            drop: () => Assert.Fail("must not drop the active knife/pistol")));
    }

    [Fact]
    public void ExecuteEnforceRestrictions_RemovesDisallowedCarriedWeaponsOnly()
    {
        var weapons = new WeaponService();
        var rule = weapons.RestrictAllExceptBySlot(2, new[] { "deagle" });
        var removed = new List<string>();
        int count = WeaponService.ExecuteEnforceRestrictions(Inventory, rule, removed.Add);
        // Knife, AK and grenade go; deagle (allowed) and C4 (always) stay.
        Assert.Equal(3, count);
        Assert.Equal(new[] { "weapon_knife", "weapon_ak47", "weapon_hegrenade" }, removed);
    }

    private sealed class AmmoTarget
    {
        public readonly List<int> Clips = new();
        public readonly List<int> Reserves = new();
        public (Action<int>, Action<int>) Setters => (Clips.Add, Reserves.Add);
    }

    [Fact]
    public void ExecuteSetClipAndAmmo_ActiveTargetIgnoresInventoryNames()
    {
        var target = new AmmoTarget();
        int? seenIndex = 99;
        bool ok = WeaponService.ExecuteSetClipAndAmmo(
            Array.Empty<string?>(), " ACTIVE ", clip: 12, reserve: null,
            index => { seenIndex = index; return target.Setters; });
        Assert.True(ok);
        Assert.Null(seenIndex); // null index = active weapon
        Assert.Equal(new[] { 12 }, target.Clips);
        Assert.Empty(target.Reserves); // untouched when not requested
    }

    [Theory]
    [InlineData("primary", 1)]
    [InlineData("1st", 1)]
    [InlineData("secondary", 2)]
    [InlineData("2nd", 2)]
    [InlineData("ak47", 1)]
    [InlineData("weapon_deagle", 2)]
    public void ExecuteSetClipAndAmmo_ResolvesSlotKeywordsAndNames(string key, int expectedIndex)
    {
        var target = new AmmoTarget();
        int? seenIndex = null;
        bool ok = WeaponService.ExecuteSetClipAndAmmo(Inventory, key, clip: -5, reserve: 40,
            index => { seenIndex = index; return target.Setters; });
        Assert.True(ok);
        Assert.Equal(expectedIndex, seenIndex);
        Assert.Equal(new[] { 0 }, target.Clips); // negative clip clamps to zero
        Assert.Equal(new[] { 40 }, target.Reserves);
    }

    [Fact]
    public void ExecuteSetClipAndAmmo_UnmatchedOrInvalidTargetWritesNothing()
    {
        bool targetAsked = false;
        Assert.False(WeaponService.ExecuteSetClipAndAmmo(Inventory, "awp", clip: 5, reserve: 5,
            _ => { targetAsked = true; return null; }));
        Assert.False(targetAsked);

        // Matched by name but the entity is already invalid: no writes.
        Assert.False(WeaponService.ExecuteSetClipAndAmmo(Inventory, "primary", clip: 5, reserve: 5,
            _ => null));
    }

    [Fact]
    public void ExecuteClipMultiplier_BoostsMatchingFirearmsOnly()
    {
        var boosted = new List<int>();
        Assert.Equal(2, WeaponService.ExecuteClipMultiplier(Inventory, "both", 1.5f, boosted.Add));
        Assert.Equal(new[] { 1, 2 }, boosted);

        boosted.Clear();
        Assert.Equal(1, WeaponService.ExecuteClipMultiplier(Inventory, "primary", 1.5f, boosted.Add));
        Assert.Equal(new[] { 1 }, boosted);

        boosted.Clear();
        Assert.Equal(2, WeaponService.ExecuteClipMultiplier(Inventory, null, 2f, boosted.Add));
        Assert.Equal(new[] { 1, 2 }, boosted); // null defaults to "both"
    }

    [Theory]
    [InlineData(1.0f)]
    [InlineData(0.5f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void ExecuteClipMultiplier_InactiveMultiplierBoostsNothing(float multiplier)
    {
        Assert.Equal(0, WeaponService.ExecuteClipMultiplier(Inventory, "both", multiplier,
            _ => Assert.Fail("must not boost")));
    }

    [Fact]
    public void ExecuteBoostClip_WritesOnlyWhenMagazineActuallyGrows()
    {
        var writes = new List<int>();
        Assert.True(WeaponService.ExecuteBoostClip(30, 30, 1.5f, writes.Add));
        Assert.Equal(new[] { 45 }, writes);

        writes.Clear();
        Assert.False(WeaponService.ExecuteBoostClip(17, 30, 1.5f, writes.Add)); // partial clip
        Assert.False(WeaponService.ExecuteBoostClip(30, 0, 1.5f, writes.Add));   // unknown base
        Assert.False(WeaponService.ExecuteBoostClip(30, 30, 1.0f, writes.Add));  // inactive
        Assert.Empty(writes);
    }

    [Fact]
    public void ExecuteRestore_StripsFirstThenGrantsSnapshotInOrder()
    {
        var weapons = new WeaponService();
        var calls = new List<string>();
        int count = weapons.ExecuteRestore(1,
            new[] { "ak47", "knife", "c4", "item_kevlar", "deagle", "" },
            strip: () => calls.Add("strip"),
            give: name => calls.Add("give:" + name));
        Assert.Equal(2, count);
        Assert.Equal(new[] { "strip", "give:weapon_ak47", "give:weapon_deagle" }, calls);
    }

    [Fact]
    public void ExecuteRestore_SkipsWeaponsForbiddenByCurrentRestrictions()
    {
        var weapons = new WeaponService();
        weapons.RestrictWeaponsBySlot(1, new[] { "ak47" });
        var given = new List<string>();
        int count = weapons.ExecuteRestore(1, new[] { "ak47", "deagle" },
            strip: () => { }, give: given.Add);
        Assert.Equal(1, count);
        Assert.Equal(new[] { "weapon_deagle" }, given);
    }
}
