using MariesWonderland.Data;

namespace MariesWonderland.AntiCheat;

/// <summary>What the game can do, taken from the game's own rules and master data; the checks measure a report against it.</summary>
/// <param name="HighestDamagePerHit">The most one hit deals: the client clamps every hit to 1..1,500,000 (`ClampDamageValue`), in every battle.</param>
/// <param name="MostHitsOfOneSkill">The most hits one skill use makes.</param>
public sealed record BattleReportLimits(int HighestDamagePerHit, int MostHitsOfOneSkill)
{
    public const int ClampedDamagePerHit = 1_500_000;

    /// <summary>The limits with the skill hit count taken from the master data's skill details (1 when it has none).</summary>
    public static BattleReportLimits CreateFromMasterData(DarkMasterMemoryDatabase masterDb)
        => new(ClampedDamagePerHit, masterDb.EntityMSkillDetail.Select(skillDetail => skillDetail.SkillHitCount).DefaultIfEmpty(1).Max());
}
