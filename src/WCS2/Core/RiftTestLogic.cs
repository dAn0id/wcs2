using System.Numerics;
using WCS2.Skills;

namespace WCS2.Core;

/// <summary>Parsed css_rifttest argument shape.</summary>
public enum RiftTestAction
{
    /// <summary>No argument: compare stock vs Workshop burst particles.</summary>
    Burst,
    /// <summary>shake: send the Belly Stomp shake to the caller only.</summary>
    Shake,
    /// <summary>teleport: Human Rift between two spots.</summary>
    Teleport,
    /// <summary>A SkillFx name: preview that effect.</summary>
    Fx,
    /// <summary>Unknown key: print the grouped help lines.</summary>
    Unknown,
}

/// <summary>How a SkillFx preview is staged in front of the caller.</summary>
public enum RiftFxStaging
{
    Vortex,
    /// <summary>Effect from a left spot onto the caller, mirrored from the right.</summary>
    Pair,
    /// <summary>Rewind ghost history along a line of spots.</summary>
    RewindHistory,
    Swap,
    Single,
}

/// <summary>
/// Pure css_rifttest parsing and staging geometry. WcsPlugin keeps the
/// root-admin / precache / alive gates and the actual particle calls; which
/// argument means what, where each preview spot lands relative to the
/// caller's eye yaw, and the exact reply wording live here.
/// </summary>
public static class RiftTestLogic
{
    /// <summary>Forward distance of every preview spot from the caller.</summary>
    public const float ForwardDistance = 128f;

    /// <summary>
    /// Exact SkillFx name match (case-insensitive); numeric enum values and
    /// partial names never select an effect.
    /// </summary>
    public static bool TrySelectFx(string key, out SkillFx fx) =>
        Enum.TryParse(key, true, out fx) && key.Equals(Enum.GetName(fx), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Classifies the first argument. Shake/teleport win over SkillFx names
    /// (neither is one), matching the historical handler order.
    /// </summary>
    public static RiftTestAction Classify(int argCount, string? arg1, out SkillFx fx)
    {
        fx = default;
        if (argCount <= 1) return RiftTestAction.Burst;
        string key = arg1 ?? string.Empty;
        if (key.Equals("shake", StringComparison.OrdinalIgnoreCase)) return RiftTestAction.Shake;
        if (key.Equals("teleport", StringComparison.OrdinalIgnoreCase)) return RiftTestAction.Teleport;
        return TrySelectFx(key, out fx) ? RiftTestAction.Fx : RiftTestAction.Unknown;
    }

    /// <summary>
    /// A spot <see cref="ForwardDistance"/> units in front of the caller,
    /// shifted <paramref name="left"/> units to their left and
    /// <paramref name="up"/> units up, from the eye yaw in degrees.
    /// </summary>
    public static Vector3 Spot(Vector3 origin, float yawDegrees, float left, float up = 0f)
    {
        float yaw = yawDegrees * (MathF.PI / 180f);
        var (sin, cos) = MathF.SinCos(yaw);
        return new Vector3(
            origin.X + ForwardDistance * cos - left * sin,
            origin.Y + ForwardDistance * sin + left * cos,
            origin.Z + up);
    }

    /// <summary>Stock-vs-Workshop burst spots (left = stock, right = custom), raised 48 units.</summary>
    public static (Vector3 Stock, Vector3 Custom) BurstSpots(Vector3 origin, float yawDegrees)
        => (Spot(origin, yawDegrees, 56f, 48f), Spot(origin, yawDegrees, -56f, 48f));

    /// <summary>Human Rift teleport endpoints, 60 units either side of center.</summary>
    public static (Vector3 From, Vector3 To) TeleportSpots(Vector3 origin, float yawDegrees)
        => (Spot(origin, yawDegrees, 60f), Spot(origin, yawDegrees, -60f));

    public static RiftFxStaging StagingFor(SkillFx fx) => fx switch
    {
        SkillFx.Vortex => RiftFxStaging.Vortex,
        SkillFx.Locust or SkillFx.Mana or SkillFx.Bolt or SkillFx.Reflect
            or SkillFx.Soul or SkillFx.Blood => RiftFxStaging.Pair,
        SkillFx.Rewind => RiftFxStaging.RewindHistory,
        SkillFx.Swap => RiftFxStaging.Swap,
        _ => RiftFxStaging.Single,
    };

    /// <summary>
    /// Preview spots for an effect, in call order: Pair = [left, right]
    /// (Soul/Blood raised 38), RewindHistory = the six ghost positions,
    /// Swap = [left, right], Single/Vortex = [center] (Strike raised 42).
    /// </summary>
    public static IReadOnlyList<Vector3> FxSpots(SkillFx fx, Vector3 origin, float yawDegrees)
    {
        return StagingFor(fx) switch
        {
            RiftFxStaging.Pair => fx is SkillFx.Soul or SkillFx.Blood
                ? [Spot(origin, yawDegrees, 70f, 38f), Spot(origin, yawDegrees, -70f, 38f)]
                : [Spot(origin, yawDegrees, 70f), Spot(origin, yawDegrees, -70f)],
            RiftFxStaging.RewindHistory =>
            [
                Spot(origin, yawDegrees, 72f), Spot(origin, yawDegrees, 48f),
                Spot(origin, yawDegrees, 24f, 10f), Spot(origin, yawDegrees, 0f, 15f),
                Spot(origin, yawDegrees, -24f, 10f), Spot(origin, yawDegrees, -48f),
                Spot(origin, yawDegrees, -72f),
            ],
            RiftFxStaging.Swap => [Spot(origin, yawDegrees, 60f), Spot(origin, yawDegrees, -60f)],
            _ => [Spot(origin, yawDegrees, 0f, fx == SkillFx.Strike ? 42f : 0f)],
        };
    }

    /// <summary>
    /// Help lines for an unknown key: Teleport/Shake first, then every
    /// SkillFx name, lowercased, nine per line.
    /// </summary>
    public static IReadOnlyList<string> HelpLines()
        => Enum.GetNames<SkillFx>().Prepend("Teleport").Prepend("Shake").Chunk(9)
            .Select(group => "[WCS2] !rifttest " + string.Join(" | ", group).ToLowerInvariant())
            .ToList();

    public const string ShakeNeedsAlive = "[WCS2] Run the shake test while alive.";
    public const string ShakeSent = "[WCS2] Sent a 0.9s Belly Stomp shake to you only.";
    public const string ShakeFailed = "[WCS2] Shake failed. Check the server log.";
    public const string RiftNotPrecached = "[WCS2] Human Rift not precached. Check mm_extra_addons and restart CS2.";
    public const string NeedsOpenArea = "[WCS2] Run this test while alive in an open area.";
    public const string FxNotPrecached = "[WCS2] Skill effects were not precached. Restart CS2 and reconnect.";
    public const string VortexUsage = "[WCS2] !rifttest vortex [seconds, 0.25 to 5]";

    public static string FormatRequested(SkillFx fx) => $"[WCS2] Requested {fx} preview.";

    public static string FormatBurstResult(string stock, string custom)
        => $"[WCS2] Left (CS2): {stock} | Right (Human Rift): {custom}";
}
