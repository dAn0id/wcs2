using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;

namespace WCS2.Skills.Primitives;

internal sealed class GroundSlamPrimitive(RoundTracker rounds) : ISkillPrimitive
{
    public string Type => "ground_slam";

    internal static float DamageAt(float damage, float distance, float radius)
    {
        if (!float.IsFinite(damage) || !float.IsFinite(distance) || !float.IsFinite(radius)
            || damage <= 0 || radius <= 0 || distance < 0 || distance > radius) return 0;
        return damage * (1f - .75f * distance / radius);
    }

    internal enum Landing { Waiting, Impact, Cancel }

    internal static Landing CheckLanding(bool grounded, int ticks, ref bool airborne)
    {
        if (ticks > 80) return Landing.Cancel;
        if (!grounded)
        {
            airborne = true;
            return Landing.Waiting;
        }
        if (airborne) return Landing.Impact;
        // A low ceiling can prevent takeoff. Stop tracking before a later unrelated jump.
        return ticks < 4 ? Landing.Waiting : Landing.Cancel;
    }

    private static bool Grounded(CCSPlayerPawn pawn) => (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0;

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var pawn = SkillHelpers.GetAlivePawn(ctx.Owner);
        var services = ctx.Services;
        if (pawn == null || !rounds.IsRoundActive || !Grounded(pawn) || !SkillHelpers.IsPlayableTeam(ctx.Owner.Team))
        {
            ctx.Activated = false;
            if (pawn != null) services.Effects.PrintChat(ctx.Owner, "Stand on the ground to slam.");
            return;
        }

        int level = ctx.SkillLevel;
        float radius = action.GetLevelFloat("radius", level, 350);
        float damage = action.GetLevelFloat("damage", level, 40);
        float force = action.GetLevelFloat("force", level, 400);
        float shake = action.GetLevelFloat("shake_duration", level, .6f);
        if (!float.IsFinite(radius) || radius <= 0 || !float.IsFinite(damage) || damage <= 0
            || !float.IsFinite(force) || force < 0 || !float.IsFinite(shake) || shake < 0)
        {
            ctx.Activated = false;
            return;
        }

        int slot = ctx.Owner.Slot, round = rounds.CurrentRoundId;
        var team = ctx.Owner.Team;
        var pawnId = ctx.Owner.PlayerPawn.Raw;
        var race = ctx.Race.Key;
        const string tag = "ground_slam";
        services.State.CancelPlayerTimersBySlot(slot, tag);
        services.Combat.PushPlayer(ctx.Owner, new Vector(0, 0, 245), additive: true);
        services.Effects.EmitSound(ctx.Owner, "Gloves.Swish", .18f);
        string cast = action.GetString("cast_message");
        if (cast.Length > 0) services.Effects.PrintChat(ctx.Owner, cast);

        // Watch the actual landing, including slopes and drops. Never detonate midair.
        int ticks = 0;
        bool airborne = false;
        services.State.SchedulePlayerTimer(ctx.Owner, .05f, () =>
        {
            var owner = Utilities.GetPlayerFromSlot(slot);
            var live = SkillHelpers.GetAlivePawn(owner);
            if (live == null || owner!.PlayerPawn.Raw != pawnId || owner.Team != team
                || rounds.CurrentRoundId != round || !rounds.IsRoundActive
                || services.Sessions.GetSession(owner)?.CurrentRaceKey != race)
            {
                services.State.CancelPlayerTimersBySlot(slot, tag);
                return;
            }
            var landing = CheckLanding(Grounded(live), ++ticks, ref airborne);
            if (landing == Landing.Waiting) return;
            services.State.CancelPlayerTimersBySlot(slot, tag);
            if (landing != Landing.Impact || SkillHelpers.CloneOrigin(owner) is not { } center) return;

            services.Effects.PlaySkillFx(SkillFx.Slam, center, owner);
            services.Effects.DrawShockwave(center, 20, radius, Color.FromArgb(220, 223, 158, 85), 4, .08f, .22f, 4, 5);
            CsTeam? enemies = services.Sessions.IsFriendlyFireAllowed() ? null : SkillHelpers.GetEnemyTeam(team);
            int hits = 0;
            foreach (var target in services.Combat.GetPlayersInRadius(center, radius, enemies, owner))
            {
                if (!SkillHelpers.IsPlayableTeam(target.Team) || SkillHelpers.CloneOrigin(target) is not { } pos) continue;
                if (action.GetBool("respect_immunity", true) && SkillHelpers.IsUltimateImmune(services, target))
                {
                    SkillHelpers.ImmunityFeedback(services, target, "Ultimate Immunity blocked Ground Slam!");
                    continue;
                }
                float x = pos.X - center.X, y = pos.Y - center.Y, z = pos.Z - center.Z;
                float amount = DamageAt(damage, MathF.Sqrt(x*x + y*y + z*z), radius);
                if (amount <= 0 || !services.Combat.DealDamage(target, owner, amount, "hegrenade",
                        ignoreArmor: action.IgnoresArmor(), damageType: action.ResolveDamageType())) continue;
                hits++;
                if (!SkillHelpers.IsAlive(target)) continue;
                if (force > 0) services.Combat.PushDirection(target, center, force, force * .65f);
                if (shake > 0) services.Effects.SendShake(target, 10, 14, shake);
            }
            if (hits == 0) services.Effects.PrintChat(owner, action.GetString("miss_message", "No enemies hit."));
        }, repeat: true, tag: tag);
    }
}
