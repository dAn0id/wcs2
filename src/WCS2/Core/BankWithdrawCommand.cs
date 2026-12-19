namespace WCS2.Core;

public enum BankWithdrawMode
{
    Menu,
    Amount,
    All
}

/// <summary>
/// Pure argument parser and withdrawal-amount clamp helper for
/// <c>!bank [amount|all]</c> / <c>!wcsbank [amount|all]</c> (WCS-68).
/// </summary>
public static class BankWithdrawCommand
{
    public const string Usage = "Usage: !bank [amount|all] (amount must be a positive number).";

    public static bool TryParse(
        string? rawArg,
        out BankWithdrawMode mode,
        out int amount,
        out string error)
    {
        mode = BankWithdrawMode.Menu;
        amount = 0;
        error = string.Empty;

        string trimmed = rawArg?.Trim().Trim('"', '\'') ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
            return true;

        if (trimmed.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            mode = BankWithdrawMode.All;
            return true;
        }

        if (int.TryParse(trimmed, out int parsed) && parsed > 0)
        {
            mode = BankWithdrawMode.Amount;
            amount = parsed;
            return true;
        }

        error = Usage;
        return false;
    }

    /// <summary>
    /// Computes how many levels <c>!bank all</c> should withdraw for the current race:
    /// at most the open skill points still needed to max every skill on the race,
    /// also bounded by the race's <c>max_level</c> (if &gt; 0) and the player's actual
    /// available bank balance.
    /// </summary>
    public static int ComputeAllWithdrawAmount(
        int bankAvailable,
        int totalSkillMaxPoints,
        int investedSkillPoints,
        int unusedSkillPoints,
        int raceLevel,
        int raceMaxLevel,
        out int openSkillPointsNeeded)
    {
        int accountedPoints = Math.Max(0, investedSkillPoints) + Math.Max(0, unusedSkillPoints);
        openSkillPointsNeeded = Math.Max(0, totalSkillMaxPoints - accountedPoints);
        int roomByMaxLevel = raceMaxLevel > 0
            ? Math.Max(0, raceMaxLevel - Math.Max(0, raceLevel))
            : int.MaxValue;
        int needed = Math.Min(openSkillPointsNeeded, roomByMaxLevel);
        return Math.Min(Math.Max(0, bankAvailable), needed);
    }
}
