using MariesWonderland.Constants;
using MariesWonderland.Helpers;

namespace MariesWonderland.AntiCheat;

/// <summary>
/// The one entry every request that carries battle data goes through before it stores anything. It runs every check in
/// <see cref="Checks"/> and refuses the call with the first inconsistency found.
/// </summary>
public static class BattleReportValidator
{
    /// <summary>The checks, in the order they run. A new rule is a new <see cref="IBattleReportCheck"/> listed here.</summary>
    public static IReadOnlyList<IBattleReportCheck> Checks { get; } = [new HighestHitCheck(), new CostumeDamageCheck()];

    /// <summary>Describes the first thing in the report that contradicts the game's rules, or null when no check finds anything.</summary>
    public static string? FindInconsistency(BattleReport report, BattleReportLimits limits, IEnumerable<IBattleReportCheck>? checks = null)
    {
        foreach (IBattleReportCheck check in checks ?? Checks)
        {
            if (check.FindInconsistency(report, limits) is { } inconsistency)
            {
                return inconsistency;
            }
        }

        return null;
    }

    /// <summary>Refuses the call (the client's error dialog) when any check finds the report inconsistent.</summary>
    public static void RefuseIfInconsistent(BattleReport report, BattleReportLimits limits)
    {
        if (FindInconsistency(report, limits) is { } inconsistency)
        {
            throw GameError.Refuse($"{BattleErrors.InconsistentBattleReport}: {inconsistency}");
        }
    }
}
