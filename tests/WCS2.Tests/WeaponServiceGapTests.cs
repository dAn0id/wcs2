using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// WeaponService routing behind the native pawn reads: drop routing,
// clip-multiplier routing, ammo target resolution with lazy inventory, and
// the invalid-weapon boost gate.
public sealed class WeaponServiceGapTests
{
    private static readonly string?[] Inventory =
        ["weapon_knife", "weapon_glock", null, "weapon_ak47"];

    [Fact]
    public void ExecuteDropWeapon_PlainDropNeverReadsInventory()
    {
        int drops = 0;
        bool ok = WeaponService.ExecuteDropWeapon(primaryOnly: false,
            inventory: () => throw new InvalidOperationException("must not read"),
            drop: () => drops++);
        Assert.True(ok);
        Assert.Equal(1, drops);
    }

    [Fact]
    public void ExecuteDropWeapon_PrimaryOnlyWithoutServicesOrPrimaryDropsNothing()
    {
        int drops = 0;
        Assert.False(WeaponService.ExecuteDropWeapon(primaryOnly: true,
            inventory: () => null, drop: () => drops++));
        Assert.False(WeaponService.ExecuteDropWeapon(primaryOnly: true,
            inventory: () => (new string?[] { "weapon_knife", "weapon_glock" },
                _ => true, _ => { }),
            drop: () => drops++));
        Assert.Equal(0, drops);
    }

    [Fact]
    public void ExecuteDropWeapon_EquipsNonActivePrimaryBeforeDropping()
    {
        var events = new List<string>();
        bool ok = WeaponService.ExecuteDropWeapon(primaryOnly: true,
            inventory: () => (Inventory,
                EquipNeeded: index => index == 3,
                Equip: index => events.Add($"equip:{index}")),
            drop: () => events.Add("drop"));
        Assert.True(ok);
        Assert.Equal(["equip:3", "drop"], events);

        events.Clear();
        ok = WeaponService.ExecuteDropWeapon(primaryOnly: true,
            inventory: () => (Inventory, _ => false, _ => events.Add("equip")),
            drop: () => events.Add("drop"));
        Assert.True(ok);
        Assert.Equal(["drop"], events); // already active: no equip needed
    }

    [Fact]
    public void ExecuteApplyClipMultiplier_InactiveAndMissingInventoryBoostNothing()
    {
        int boosts = 0;
        foreach (float multiplier in new[] { 1f, 1.001f, float.NaN, float.PositiveInfinity })
        {
            Assert.Equal(0, WeaponService.ExecuteApplyClipMultiplier("both", multiplier,
                boostActive: () => boosts++,
                inventory: () => throw new InvalidOperationException("must not read")));
        }
        Assert.Equal(0, WeaponService.ExecuteApplyClipMultiplier("both", 1.5f,
            boostActive: () => boosts++, inventory: () => null));
        Assert.Equal(0, boosts);
    }

    [Fact]
    public void ExecuteApplyClipMultiplier_ActiveBoostsOnlyActiveWithoutInventory()
    {
        int activeBoosts = 0;
        Assert.Equal(1, WeaponService.ExecuteApplyClipMultiplier(" ACTIVE ", 1.5f,
            boostActive: () => activeBoosts++,
            inventory: () => throw new InvalidOperationException("must not read")));
        Assert.Equal(1, activeBoosts);
    }

    [Fact]
    public void ExecuteApplyClipMultiplier_InventoryBoostsMatchingFirearms()
    {
        var boosted = new List<int>();
        Assert.Equal(2, WeaponService.ExecuteApplyClipMultiplier(null, 1.5f,
            boostActive: () => Assert.Fail("active must not boost for both"),
            inventory: () => (Inventory, boosted.Add)));
        Assert.Equal([1, 3], boosted); // glock + ak47, knife/null skipped

        boosted.Clear();
        Assert.Equal(1, WeaponService.ExecuteApplyClipMultiplier("primary", 1.5f,
            boostActive: () => { }, inventory: () => (Inventory, boosted.Add)));
        Assert.Equal([3], boosted);
    }

    [Fact]
    public void ResolveAmmoTarget_ActiveVsIndexedAndInvalidTargets()
    {
        var weapons = new[] { "knife", "ak47" };
        (Action<int>, Action<int>) Setters(string w) => (_ => { }, _ => { });

        var active = WeaponService.ResolveAmmoTarget<string>(null,
            active: () => weapons[1], at: i => weapons[i], isValid: _ => true, Setters);
        Assert.NotNull(active);

        int? askedIndex = null;
        var indexed = WeaponService.ResolveAmmoTarget<string>(0,
            active: () => throw new InvalidOperationException("must not read active"),
            at: i => { askedIndex = i; return weapons[i]; },
            isValid: _ => true, Setters);
        Assert.NotNull(indexed);
        Assert.Equal(0, askedIndex);

        Assert.Null(WeaponService.ResolveAmmoTarget<string>(null,
            active: () => null, at: i => weapons[i], isValid: _ => true, Setters));
        Assert.Null(WeaponService.ResolveAmmoTarget<string>(1,
            active: () => weapons[0], at: _ => null, isValid: _ => true, Setters));
        Assert.Null(WeaponService.ResolveAmmoTarget<string>(1,
            active: () => weapons[0], at: i => weapons[i], isValid: _ => false, Setters));
    }

    [Fact]
    public void ExecuteSetClipAndAmmo_ActiveTargetNeverReadsInventoryNames()
    {
        int? clip = null, reserve = null;
        bool ok = WeaponService.ExecuteSetClipAndAmmo(
            names: () => throw new InvalidOperationException("must not read"),
            "active", clip: 12, reserve: -3,
            targetAt: index =>
            {
                Assert.Null(index);
                return (v => clip = v, v => reserve = v);
            });
        Assert.True(ok);
        Assert.Equal(12, clip);
        Assert.Equal(0, reserve); // clamped

        // Slot targets do read the names and resolve the matched index.
        int? matched = null;
        ok = WeaponService.ExecuteSetClipAndAmmo(
            names: () => Inventory, "primary", clip: 30, reserve: null,
            targetAt: index => { matched = index; return (v => clip = v, v => reserve = v); });
        Assert.True(ok);
        Assert.Equal(3, matched);
        Assert.Equal(30, clip);
    }

    [Fact]
    public void ExecuteBoostWeaponClip_InvalidWeaponIsNeverReadOrWritten()
    {
        Assert.False(WeaponService.ExecuteBoostWeaponClip(weaponValid: false,
            clip: () => throw new InvalidOperationException("must not read"),
            baseMaxClip: () => throw new InvalidOperationException("must not read"),
            multiplier: 1.5f,
            setClip: _ => Assert.Fail("must not write")));

        int? written = null;
        Assert.True(WeaponService.ExecuteBoostWeaponClip(weaponValid: true,
            clip: () => 30, baseMaxClip: () => 30, multiplier: 1.5f,
            setClip: v => written = v));
        Assert.Equal(45, written);

        // Partially spent clip: read but never written.
        Assert.False(WeaponService.ExecuteBoostWeaponClip(weaponValid: true,
            clip: () => 29, baseMaxClip: () => 30, multiplier: 1.5f,
            setClip: _ => Assert.Fail("must not write")));
    }
}
