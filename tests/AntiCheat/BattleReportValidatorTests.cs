using MariesWonderland.AntiCheat;
using MariesWonderland.Proto.Battle;

namespace MariesWonderland.Tests.AntiCheat;

public class BattleReportValidatorTests
{
    private static readonly BattleReportLimits Limits = new(HighestDamagePerHit: 1_500_000, MostHitsOfOneSkill: 5);

    private static BattleReport ReportOf(int highestHit, long costumeDamage, int costumeHitCount)
        => new(highestHit, [new CostumeBattleInfo { TotalDamage = costumeDamage, HitCount = costumeHitCount }]);

    [Theory]
    [InlineData(1_500_000, 103_471_617, 52)]   // a real Subjugation wave: more than 1.5M per reported hit, a skill hits up to 5 times
    [InlineData(0, 0, 0)]
    [InlineData(158_248, 430_902, 4)]
    public void FindProblem_AcceptsWhatTheGameCanDeal(int highestHit, long costumeDamage, int costumeHitCount)
        => Assert.Null(BattleReportValidator.FindInconsistency(ReportOf(highestHit, costumeDamage, costumeHitCount), Limits));

    [Theory]
    [InlineData(1_500_001, 0, 0)]
    [InlineData(-1, 0, 0)]
    [InlineData(100, 7_500_001, 1)]            // a hit of a 5-hit skill can't pass 5 times 1.5M
    [InlineData(100, 1, 0)]                    // damage with no hit
    [InlineData(100, -5, 1)]
    public void FindProblem_ReportsWhatTheGameCannotDeal(int highestHit, long costumeDamage, int costumeHitCount)
        => Assert.NotNull(BattleReportValidator.FindInconsistency(ReportOf(highestHit, costumeDamage, costumeHitCount), Limits));

    [Fact]
    public void FindProblem_RunsEveryCheckItIsGiven_SoANewRuleIsOneClass()
    {
        BattleReport report = ReportOf(100, 100, 1);

        Assert.Null(BattleReportValidator.FindInconsistency(report, Limits));
        Assert.Equal("never", BattleReportValidator.FindInconsistency(report, Limits, [new AlwaysImpossibleCheck()]));
    }

    private sealed class AlwaysImpossibleCheck : IBattleReportCheck
    {
        public string? FindInconsistency(BattleReport report, BattleReportLimits limits) => "never";
    }
}
