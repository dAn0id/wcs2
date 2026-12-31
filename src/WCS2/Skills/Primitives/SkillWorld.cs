using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Memory;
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
    // Deferred callbacks can run after a disconnect or slot reuse. Read native
    // identity fields only after confirming the controller is still valid.
    internal bool IsSameHuman([NotNullWhen(true)] CCSPlayerController? player, ulong expectedSteamId)
        => player != null && EntityValid(player) && !IsBot(player) && SteamId(player) == expectedSteamId;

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
    public virtual Vector? PawnOrigin(CCSPlayerController player)
    {
        var pawn = player.PlayerPawn?.Value;
        return pawn is { IsValid: true } ? pawn.AbsOrigin : null;
    }
    public virtual Vector? PlayerOrigin(CCSPlayerController player) => Pawn(player)?.AbsOrigin;
    public virtual IEnumerable<CCSPlayerController> Players() => Utilities.GetPlayers();
    public virtual bool Connected(CCSPlayerController player) => player.Connected == PlayerConnectedState.Connected;
    public virtual bool PawnAlive(CCSPlayerController player) => player.PawnIsAlive;
    public virtual GameTimer Schedule(BasePlugin plugin, float seconds, Action callback, TimerFlags flags)
        => plugin.AddTimer(
            WCS2.Services.EffectsService.SafeDuration(seconds, 0.01f, 3600f, 0.01f),
            callback, flags);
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
    // Max health is written independently of current health when a same-life
    // reset removes the previous race's spawn bonus (HP and max move by
    // different amounts once the player has taken damage).
    public virtual void WriteMaxHealth(CCSPlayerPawn pawn, int value)
    {
        pawn.MaxHealth = value;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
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

    // --- Native pawn writes/reads for PlayerStateManager and TeleportService ---
    // Live bodies are the exact schema writes those services performed inline;
    // routing them through here lets tests drive the state logic on token
    // pawns and record what would have been written to the real pawn.

    public virtual bool EntityValid(CBaseEntity? entity) => entity != null && entity.IsValid;
    public virtual void RemoveEntity(CBaseEntity entity)
    {
        try
        {
            if (entity != null && entity.IsValid)
                entity.Remove();
        }
        catch { /* entity may already be freed */ }
    }

    // Deferred-removal identity (audit low): capture index+handle when an
    // entity is tracked and re-check before removing it later, so a recycled
    // entity index never causes a foreign entity to be removed.
    public virtual (uint Index, uint Handle) EntityIdentity(CBaseEntity entity)
    {
        try { return (entity.Index, entity.EntityHandle.Raw); }
        catch { return (0, 0); }
    }

    public virtual void RemoveTrackedEntity(CBaseEntity? entity, uint index, uint handle)
    {
        if (entity == null) return;
        if (handle != 0)
        {
            var (liveIndex, liveHandle) = EntityIdentity(entity);
            if (liveIndex != index || liveHandle != handle) return;
        }
        RemoveEntity(entity);
    }
    public virtual bool PawnEntityAlive(CCSPlayerPawn? pawn) =>
        pawn != null && pawn.IsValid && pawn.LifeState == (byte)LifeState_t.LIFE_ALIVE;
    public virtual uint PawnIndexOf(CCSPlayerController player) =>
        player.PlayerPawn?.Value is { IsValid: true } pawn ? pawn.Index : 0u;
    public virtual bool HasPawnHandle(CCSPlayerController player, out uint raw)
    {
        if (player.PlayerPawn is { } handle)
        {
            raw = handle.Raw;
            return true;
        }
        raw = 0;
        return false;
    }
    public virtual Color RenderOf(CCSPlayerPawn pawn) => pawn.Render;
    public virtual uint FlagsOf(CCSPlayerPawn pawn) => pawn.Flags;
    public virtual float ViewOffsetZ(CCSPlayerPawn pawn) => pawn.ViewOffset.Z;
    public virtual MoveType_t MoveTypeOf(CCSPlayerPawn pawn) => pawn.MoveType;
    public virtual float VelocityModifierOf(CCSPlayerPawn pawn) => pawn.VelocityModifier;
    public virtual PlayerButtons ButtonsOf(CCSPlayerController player) => player.Buttons;
    public virtual int TickCount => Server.TickCount;
    public virtual void PrintToChat(CCSPlayerController player, string message) => player.PrintToChat(message);
    public virtual void PrintToCenter(CCSPlayerController player, string message) => player.PrintToCenter(message);
    public virtual void EnforceKnife(CCSPlayerPawn pawn)
    {
        var weapons = pawn.WeaponServices;
        if (weapons == null) return;
        var active = weapons.ActiveWeapon;
        if (active.Value is { IsValid: true } current && Services.WeaponService.IsKnifeName(current.DesignerName))
            return;

        // Select the owned knife, including custom skins, without dropping or granting gear.
        foreach (var handle in weapons.MyWeapons)
        {
            if (handle?.Value is not { IsValid: true } weapon || !Services.WeaponService.IsKnifeName(weapon.DesignerName))
                continue;
            active.Raw = handle.Raw;
            Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pWeaponServices");
            return;
        }
    }

    public virtual void ExecuteClientCommand(CCSPlayerController player, string command) =>
        player.ExecuteClientCommand(command);
    public virtual Vector? EntityOrigin(CBaseEntity entity) => entity.AbsOrigin;
    public virtual bool SameEntity(CCSPlayerController a, CCSPlayerController b) => a.Handle == b.Handle;
    // Exact concealed check EffectsService used inline: a valid pawn rendered
    // nearly transparent (invisibility), not merely a missing pawn.
    public virtual bool Concealed(CCSPlayerController player) =>
        player.PlayerPawn.Value is { IsValid: true } pawn && pawn.Render.A < 100;

    public virtual void WriteVelocityModifier(CCSPlayerPawn pawn, float value)
    {
        pawn.VelocityModifier = value;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_flVelocityModifier");
    }
    public virtual void WriteGravity(CCSPlayerPawn pawn, float scale)
    {
        pawn.GravityScale = scale;
        pawn.ActualGravityScale = scale;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_flGravityScale");
    }
    // Updates both MoveType and CS2's m_nActualMoveType schema field so freeze/fly/noclip transitions take effect immediately
    public virtual void WriteMoveType(CCSPlayerPawn pawn, MoveType_t moveType)
    {
        pawn.MoveType = moveType;
        Schema.SetSchemaValue(pawn.Handle, "CBaseEntity", "m_nActualMoveType", (byte)moveType);
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
    }
    public virtual void WriteRender(CBaseModelEntity entity, Color color)
    {
        entity.RenderMode = color.A < 255 ? RenderMode_t.kRenderTransAlpha : RenderMode_t.kRenderNormal;
        entity.Render = color;
        Utilities.SetStateChanged(entity, "CBaseModelEntity", "m_nRenderMode");
        Utilities.SetStateChanged(entity, "CBaseModelEntity", "m_clrRender");
    }
    public virtual IReadOnlyList<CBaseModelEntity> GearEntities(CCSPlayerPawn pawn)
    {
        var gear = new List<CBaseModelEntity>();
        if (pawn.WeaponServices?.MyWeapons != null)
        {
            foreach (var handle in pawn.WeaponServices.MyWeapons)
            {
                var weapon = handle?.Value;
                if (weapon != null && weapon.IsValid)
                    gear.Add(weapon);
            }
        }
        if (pawn.MyWearables != null)
        {
            foreach (var handle in pawn.MyWearables)
            {
                var wearable = handle?.Value;
                if (wearable != null && wearable.IsValid)
                    gear.Add(wearable);
            }
        }
        return gear;
    }
    public virtual void WriteGlow(CCSPlayerPawn pawn, bool enabled, Color color)
    {
        try
        {
            var glow = pawn.Glow;
            if (glow == null) return;
            glow.GlowColorOverride = enabled ? color : Color.FromArgb(0, 0, 0, 0);
            glow.GlowType = enabled ? 3 : 0;
            glow.GlowTeam = -1;
            glow.GlowRange = enabled ? 5000 : 0;
            glow.GlowRangeMin = 0;
            glow.Glowing = enabled;
            Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_Glow");
        }
        catch { /* ignore if glow schema unavailable */ }
    }
    public virtual void WriteFov(CCSPlayerController player, uint fov)
    {
        player.DesiredFOV = fov;
        Utilities.SetStateChanged(player, "CBasePlayerController", "m_iDesiredFOV");
    }
    // Applies model and skeleton scale, notifying m_CBodyComponent on both current and next frame for reliable client sync
    public virtual void WriteScale(CCSPlayerPawn pawn, float scale)
    {
        pawn.AcceptInput("SetScale", null, null, scale.ToString(CultureInfo.InvariantCulture));
        var skel = pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance();
        if (skel != null)
        {
            skel.Scale = scale;
        }
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_CBodyComponent");
        Server.NextFrame(() =>
        {
            if (pawn.IsValid)
                Utilities.SetStateChanged(pawn, "CBaseEntity", "m_CBodyComponent");
        });
    }
    public virtual bool HasCollision(CCSPlayerPawn pawn) => pawn.Collision != null;
    public virtual void WriteCollisionGroup(CCSPlayerPawn pawn, byte group)
    {
        pawn.Collision!.CollisionGroup = group;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_Collision");
    }
    public virtual int? CashAccount(CCSPlayerController player) => player.InGameMoneyServices?.Account;
    public virtual void WriteCash(CCSPlayerController player, int amount)
    {
        player.InGameMoneyServices!.Account = amount;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
    }
    public virtual void WriteHelmet(CCSPlayerPawn pawn)
    {
        if (pawn.ItemServices == null) return;
        var itemSvc = new CCSPlayer_ItemServices(pawn.ItemServices.Handle);
        itemSvc.HasHelmet = true;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_pItemServices");
    }

    // Creates, spawns and parents the disguise prop; null when creation failed
    // so callers never hide the player model without a prop to show instead.
    public virtual CDynamicProp? CreatePropDisguise(CCSPlayerPawn pawn, string modelPath)
    {
        // Unsafe config model paths never reach the engine (audit M5), and
        // the model is supplied via spawn KeyValues: SetModel before
        // DispatchSpawn triggers CS2's EF_IN_STAGING_LIST assertion
        // (audit M4, same path as the PlayerModels probe).
        if (!WCS2.Services.EffectsService.IsSafeResourcePath(modelPath, ".vmdl"))
            return null;
        CDynamicProp? prop = null;
        try
        {
            prop = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic_override");
            if (prop == null || !prop.IsValid) return null;
            using var keys = new CEntityKeyValues();
            keys.SetString("model", modelPath.Trim());
            prop.DispatchSpawn(keys);
            if (!prop.IsValid) return null;
            prop.Teleport(pawn.AbsOrigin ?? Vector.Zero, pawn.AbsRotation ?? QAngle.Zero, Vector.Zero);
            prop.AcceptInput("SetParent", pawn, prop, "!activator");
            return prop;
        }
        catch
        {
            if (prop is { IsValid: true })
            {
                try { prop.Remove(); } catch { /* already removed */ }
            }
            return null;
        }
    }
    public virtual uint PropIndex(CDynamicProp prop) => prop.Index;

    // --- Active weapon access for clip/recoil/attack-speed tick logic ---
    public virtual (CBasePlayerWeapon? Weapon, uint Raw) ActiveWeapon(CCSPlayerPawn pawn)
    {
        var handle = pawn.WeaponServices?.ActiveWeapon;
        return (handle?.Value, handle?.Raw ?? 0u);
    }
    public virtual nint WeaponHandle(CBasePlayerWeapon weapon) => weapon.Handle;
    public virtual CCSWeaponBase WrapWeapon(nint handle) => new(handle);
    public virtual bool WeaponInReload(CCSWeaponBase weapon) => weapon.InReload;
    public virtual int ClipOf(CBasePlayerWeapon weapon) => weapon.Clip1;
    public virtual int ReserveOf(CBasePlayerWeapon weapon) => weapon.ReserveAmmo[0];
    public virtual void WriteClip(CBasePlayerWeapon weapon, int clip)
    {
        weapon.Clip1 = clip;
    }
    public virtual void NotifyClipChanged(CBasePlayerWeapon weapon) =>
        Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_iClip1");
    public virtual int BaseMaxClip(CBasePlayerWeapon weapon) => WCS2.Services.WeaponService.GetBaseMaxClip(weapon);
    public virtual void BoostClip(CBasePlayerWeapon weapon, float multiplier) =>
        WCS2.Services.WeaponService.BoostWeaponClip(weapon, multiplier);
    public virtual int NextAttackTickOf(CBasePlayerWeapon weapon) => weapon.NextPrimaryAttackTick;
    public virtual void WriteNextAttackTick(CBasePlayerWeapon weapon, int tick)
    {
        weapon.NextPrimaryAttackTick = tick;
        Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
    }
    public virtual nint? MovementServicesHandle(CCSPlayerPawn pawn) => pawn.MovementServices?.Handle;
    public virtual CCSPlayer_MovementServices WrapMovementServices(nint handle) => new(handle);
    public virtual ulong? MovementButtonState(CCSPlayer_MovementServices services)
    {
        var buttons = services.Buttons;
        return buttons != null && buttons.ButtonStates.Length > 0 ? buttons.ButtonStates[0] : null;
    }
    public virtual ulong? MovementButtonState(CCSPlayerPawn pawn)
    {
        var buttons = pawn.MovementServices?.As<CCSPlayer_MovementServices>()?.Buttons;
        return buttons != null && buttons.ButtonStates.Length > 0 ? buttons.ButtonStates[0] : null;
    }

    // weapon_fire can run before the engine applies the kick. Reconcile again on tick.
    // Leave damage flinch (unpredictable punch), fire gating and global cvars alone.
    public virtual void SuppressRecoil(CCSPlayerPawn pawn, CCSWeaponBase weapon)
    {
        if (weapon.AccuracyPenalty != 0)
        {
            weapon.AccuracyPenalty = 0;
            Utilities.SetStateChanged(weapon, "CCSWeaponBase", "m_fAccuracyPenalty");
        }
        if (weapon.IRecoilIndex != 0 || weapon.FlRecoilIndex != 0)
        {
            weapon.IRecoilIndex = 0;
            weapon.FlRecoilIndex = 0;
            if (Schema.IsSchemaFieldNetworked("CCSWeaponBase", "m_flRecoilIndex"))
                Utilities.SetStateChanged(weapon, "CCSWeaponBase", "m_flRecoilIndex");
            if (Schema.IsSchemaFieldNetworked("CCSWeaponBase", "m_iRecoilIndex"))
                Utilities.SetStateChanged(weapon, "CCSWeaponBase", "m_iRecoilIndex");
        }
        if (pawn.AimPunchServices is not { } punch) return;
        var angle = punch.PredictableBaseAngle;
        var velocity = punch.PredictableBaseAngleVel;
        if (angle.X == 0 && angle.Y == 0 && angle.Z == 0 &&
            velocity.X == 0 && velocity.Y == 0 && velocity.Z == 0) return;
        angle.X = angle.Y = angle.Z = 0;
        velocity.X = velocity.Y = velocity.Z = 0;
        if (Schema.IsSchemaFieldNetworked("CCSPlayerPawn", "m_pAimPunchServices"))
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_pAimPunchServices");
    }

    // --- TeleportService native access ---
    public virtual void Respawn(CCSPlayerController player) => player.Respawn();
    public virtual IReadOnlyList<Vector> SpawnOrigins(CsTeam team)
    {
        string entityName = team == CsTeam.Terrorist ? "info_player_terrorist" : "info_player_counterterrorist";
        return Utilities.FindAllEntitiesByDesignerName<SpawnPoint>(entityName)
            .Where(s => s != null && s.IsValid && s.AbsOrigin != null)
            .Select(s => new Vector(s.AbsOrigin!.X, s.AbsOrigin.Y, s.AbsOrigin.Z))
            .ToList();
    }
}
