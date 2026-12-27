using System.Diagnostics.CodeAnalysis;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using CounterStrikeSharp.API.Modules.Timers;
using GameTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace WCS2.Skills.Primitives;

// Access to native game state for primitives. The shared live adapter is stateless.
internal class SkillWorld
{
    internal static readonly SkillWorld Live = new();
    public virtual bool IsAlive([NotNullWhen(true)] CCSPlayerController? player) => SkillHelpers.IsAlive(player);
    public virtual bool IsValidPlayer([NotNullWhen(true)] CCSPlayerController? player) => SkillHelpers.IsValidPlayer(player);
    public virtual Vector? CloneOrigin(CCSPlayerController? player) => SkillHelpers.CloneOrigin(player);
    public virtual int Slot(CCSPlayerController player) => player.Slot;
    public virtual ulong SteamId(CCSPlayerController player) => player.SteamID;
    public virtual bool IsHltv(CCSPlayerController player) => player.IsHLTV;
    public virtual bool IsBot(CCSPlayerController player) => player.IsBot;
    public virtual CsTeam Team(CCSPlayerController player) => player.Team;
    public virtual string Name(CCSPlayerController player) => player.PlayerName;
    public virtual int GetCash(CCSPlayerController? player) => SkillHelpers.GetCash(player);
    public virtual float Time => Server.CurrentTime;
    public virtual CCSPlayerController? Find(int slot) => Utilities.GetPlayerFromSlot(slot);
    public virtual bool HasWeapon(CCSPlayerController player, IWeaponService weapons, string weapon)
        => SkillHelpers.PlayerHasWeapon(player, weapons, weapon);
    public virtual bool IsHidden(CCSPlayerController player) => player.PlayerPawn.Value?.Render.A < 100;
    public virtual bool IsVisible(CCSPlayerController player) => player.PlayerPawn.Value?.Render.A >= 100;
    public virtual CCSPlayerPawn? GetAlivePawn(CCSPlayerController? player) => SkillHelpers.GetAlivePawn(player);

    // Combat and state resets use the original pawn checks, including during disconnect.
    public virtual bool TryLivePawn([NotNullWhen(true)] CCSPlayerController? player, out CCSPlayerPawn pawn)
        => PlayerStateManager.TryGetAlivePawn(player, out pawn);
    public virtual CCSPlayerPawn? Pawn(CCSPlayerController player) => player.PlayerPawn?.Value;
    public virtual Vector? PlayerOrigin(CCSPlayerController player) => Pawn(player)?.AbsOrigin;
    public virtual IEnumerable<CCSPlayerController> Players() => Utilities.GetPlayers();
    public virtual bool Connected(CCSPlayerController player) => player.Connected == PlayerConnectedState.Connected;
    public virtual bool PawnAlive(CCSPlayerController player) => player.PawnIsAlive;
    public virtual GameTimer Schedule(BasePlugin plugin, float seconds, Action callback, TimerFlags flags)
        => plugin.AddTimer(seconds, callback, flags);
    public virtual void Cancel(GameTimer timer) => timer.Kill();
    public virtual void CommitDeath(CCSPlayerController player) => player.CommitSuicide(false, true);
    public virtual void PrintToChatAll(string message) => Server.PrintToChatAll(message);
    public virtual void NextFrame(Action action) => Server.NextFrame(action);
    public virtual string MapName => Server.MapName;
    public virtual void WriteHealth(CCSPlayerPawn pawn, int value, bool setMax = false)
    {
        pawn.Health = value;
        if (setMax)
        {
            pawn.MaxHealth = value;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
        }
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
    }
    public virtual void WriteArmor(CCSPlayerPawn pawn, int value)
    {
        pawn.ArmorValue = value;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
    }

    public virtual int HealthOf(CCSPlayerPawn pawn) => pawn.Health;
    public virtual int MaxHealthOf(CCSPlayerPawn pawn) => pawn.MaxHealth;
    public virtual int ArmorOf(CCSPlayerPawn pawn) => pawn.ArmorValue;

    internal void ImmunityFeedback(ISkillServices services, CCSPlayerController target, string message)
    {
        services.Effects.PrintChat(target, message);
        if (CloneOrigin(target) is { } point) services.Effects.PlaySkillFx(SkillFx.Immune, point, target);
    }

    public bool IsUltimateImmune(ISkillServices services, CCSPlayerController target)
    {
        return IsValidPlayer(target)
            && services.State.IsUltimateImmune(Slot(target));
    }

    public virtual Vector? Origin(CCSPlayerPawn? pawn) => pawn?.AbsOrigin;
    public virtual Vector? AnyOrigin(CCSPlayerController player) => SkillHelpers.GetAnyPawn(player)?.AbsOrigin;
    public virtual QAngle Angles(CCSPlayerPawn pawn) => pawn.EyeAngles;
    public virtual float EyeHeight(CCSPlayerPawn pawn) => pawn.ViewOffset.Z > 1f ? pawn.ViewOffset.Z : 64f;
    public virtual Vector Velocity(CCSPlayerPawn pawn) => pawn.AbsVelocity;
    public virtual float VerticalSpeed(CCSPlayerPawn pawn) => pawn.AbsVelocity?.Z ?? 0f;
    public virtual void Move(CCSPlayerPawn pawn, Vector? destination, QAngle? angles, Vector velocity) =>
        pawn.Teleport(destination, angles, velocity);
    public virtual bool Grounded(CCSPlayerPawn pawn) => (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0;
    public virtual uint PawnId(CCSPlayerController player) => player.PlayerPawn.Raw;
    public virtual bool IsEnemy(CCSPlayerController a, CCSPlayerController b, bool ffa) =>
        SkillHelpers.IsEnemy(a, b, ffa);

    public virtual IEnumerable<CCSPlayerController> DeadPlayers() =>
        Utilities.GetPlayers().Where(p => IsValidPlayer(p) && !p.PawnIsAlive);

    public virtual DamageTypes_t HitType(SkillContext ctx) =>
        ctx.DamageInfo is { } hit && hit.Damage > 0 ? (DamageTypes_t)hit.BitsDamageType : 0;
    public virtual int? CurrentHealth(CCSPlayerController player) => player.PlayerPawn.Value?.Health;
    public virtual bool EntityValid(CCSPlayerController player) => player.IsValid;
    public virtual bool Warmup => ShopService.PurchasesBlocked();
    public virtual bool AwardsEnabled => !Warmup &&
        (ConVar<bool>.Find("mp_playercashawards")?.Value ?? true);
    public virtual int? Account(CCSPlayerController player) => player.InGameMoneyServices?.Account;
    public virtual int CashRoom(CCSPlayerController player) => ShopEconomy.Room(player);
    public virtual void AdjustCash(CCSPlayerController player, int delta) => ShopEconomy.Adjust(player, delta);
    public virtual float AwardFactor => ConVar<float>.Find("cash_player_killed_enemy_factor")?.Value ?? 1f;
    public virtual int KillAward(CCSPlayerController player, bool grenade)
    {
        if (grenade) return ConVar<int>.Find("cash_player_killed_enemy_default")?.Value ?? 300;
        var weapon = player.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        return weapon is { IsValid: true } ? weapon.As<CCSWeaponBase>().VData?.KillAward ?? 0 : 0;
    }
}
