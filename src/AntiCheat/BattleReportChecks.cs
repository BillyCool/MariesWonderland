namespace MariesWonderland.AntiCheat;

/// <summary>The highest single hit can't be negative or above what one hit can deal.</summary>
public sealed class HighestHitCheck : IBattleReportCheck
{
    public string? FindInconsistency(BattleReport report, BattleReportLimits limits)
        => report.HighestHit < 0 || report.HighestHit > limits.HighestDamagePerHit ? $"the highest hit is {report.HighestHit}" : null;
}

/// <summary>
/// A costume's total is at most its hit count times the most hits of a skill times the most one hit deals. The client's hit
/// count counts skill hits only, so the bound is loose (real runs sit at a third of it): it catches made-up numbers, not
/// careful ones.
/// </summary>
public sealed class CostumeDamageCheck : IBattleReportCheck
{
    public string? FindInconsistency(BattleReport report, BattleReportLimits limits)
    {
        foreach (Proto.Battle.CostumeBattleInfo costume in report.Costumes)
        {
            long mostDamagePossible = (long)Math.Max(costume.HitCount, 0) * Math.Max(limits.MostHitsOfOneSkill, 1) * limits.HighestDamagePerHit;
            if (costume.HitCount < 0 || costume.TotalDamage < 0 || costume.TotalDamage > mostDamagePossible)
            {
                return $"a costume dealt {costume.TotalDamage} in {costume.HitCount} hits";
            }
        }

        return null;
    }
}
