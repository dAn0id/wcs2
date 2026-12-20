using System.Globalization;

namespace WCS2.Core;

/// <summary>
/// In-memory per-player counters for the current map session (WCS-98,
/// <c>!wcssession</c>). XP and level-ups are recorded at the single
/// <c>GiveXp</c> award point with the amounts actually granted (after event
/// multiplier, rested XP and min-players gating), kills/deaths are
/// human-vs-human only. Never persisted; reset on map change and disconnect.
/// </summary>
public sealed class MapSessionStats
{
    public int Kills { get; private set; }
    public int Deaths { get; private set; }
    public int XpGained { get; private set; }
    public int LevelsGained { get; private set; }

    public void RecordKill() => Kills++;

    public void RecordDeath() => Deaths++;

    public void RecordXpAward(int xpAwarded, int levelsGained)
    {
        if (xpAwarded > 0)
            XpGained += xpAwarded;
        if (levelsGained > 0)
            LevelsGained += levelsGained;
    }

    public void Reset()
    {
        Kills = 0;
        Deaths = 0;
        XpGained = 0;
        LevelsGained = 0;
    }

    /// <summary>K/D ratio; with no deaths yet the kill count itself is the ratio.</summary>
    public double KillDeathRatio => Deaths == 0 ? Kills : (double)Kills / Deaths;

    /// <summary>Formats the compact 2-line chat summary for <c>!wcssession</c>.</summary>
    public IReadOnlyList<string> FormatChatLines(string raceName, int raceLevel)
    {
        string kd = KillDeathRatio.ToString("0.00", CultureInfo.InvariantCulture);
        return
        [
            $"Map session ({raceName} Lvl {raceLevel}): {Kills} kills / {Deaths} deaths (K/D {kd})",
            $"  +{XpGained} XP gained, +{LevelsGained} level-ups this map"
        ];
    }
}
