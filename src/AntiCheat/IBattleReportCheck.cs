namespace MariesWonderland.AntiCheat;

/// <summary>
/// One rule a battle report must follow. A check never changes anything and never fails on a report it has no opinion
/// about: it returns null unless the report cannot be true. Add a check to <see cref="BattleReportValidator.Checks"/>.
/// </summary>
public interface IBattleReportCheck
{
    /// <summary>Describes what in the report contradicts the game's rules, or null when this check finds nothing wrong.</summary>
    string? FindInconsistency(BattleReport report, BattleReportLimits limits);
}
