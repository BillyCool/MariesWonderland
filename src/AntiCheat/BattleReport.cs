using MariesWonderland.Proto.Battle;

namespace MariesWonderland.AntiCheat;

/// <summary>
/// What a client reports about a battle (or a part of one), whichever request carried it. Checks read this, not the
/// request, so a new check works for every battle request once it reads a field the report already holds; add a field
/// here and fill it where the requests are turned into reports.
/// </summary>
/// <param name="HighestHit">The highest damage of a single hit; 0 when the request has none.</param>
/// <param name="Costumes">The damage and hit count of each costume.</param>
public sealed record BattleReport(int HighestHit, IReadOnlyList<CostumeBattleInfo> Costumes);
