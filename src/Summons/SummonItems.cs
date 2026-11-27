using System.Collections.Concurrent;
using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;

namespace MariesWonderland.Summons;

/// <summary>A costume as the gacha sees it. <see cref="Released"/> is its catalog term's start (0 = no term row).</summary>
public sealed record SummonCostume(int Id, RarityType Rarity, int CharacterId, int Emblem, bool InCatalog, long Released, bool Summonable);

/// <summary>A weapon as the gacha sees it. <see cref="Eligible"/>: in the catalog, not an evolved form, not restricted.</summary>
public sealed record SummonWeapon(int Id, RarityType Rarity, AttributeType Attribute, bool InCatalog, long Released, bool Eligible);

/// <summary>
/// Everything the gacha needs from master data, read once per master data snapshot: costumes and weapons with their
/// release dates and eligibility, banner rows, shards, and the weapons with a skill of a given behaviour.
/// </summary>
public sealed class SummonItems
{
    private readonly DarkMasterMemoryDatabase _db;
    private readonly ConcurrentDictionary<SkillBehaviourType, IReadOnlySet<int>> _skillWeapons = new();

    private SummonItems(DarkMasterMemoryDatabase db)
    {
        _db = db;
        Dictionary<int, long> termStart = [];
        foreach (EntityMCatalogTerm term in db.EntityMCatalogTerm)
        {
            termStart[term.CatalogTermId] = term.StartDatetime;
        }

        Dictionary<int, int> costumeTerm = [];
        foreach (EntityMCatalogCostume row in db.EntityMCatalogCostume)
        {
            costumeTerm.TryAdd(row.CostumeId, row.CatalogTermId);
        }

        Dictionary<int, int> weaponTerm = [];
        foreach (EntityMCatalogWeapon row in db.EntityMCatalogWeapon)
        {
            weaponTerm.TryAdd(row.WeaponId, row.CatalogTermId);
        }

        HashSet<int> evolved = [];
        foreach (IGrouping<int, EntityMWeaponEvolutionGroup> chain in db.EntityMWeaponEvolutionGroup.GroupBy(r => r.WeaponEvolutionGroupId))
        {
            evolved.UnionWith(chain.OrderBy(r => r.EvolutionOrder).Skip(1).Select(r => r.WeaponId));
        }

        // A costume with duplicate exchange items is one the gacha can hand out; starter, story and event costumes have none.
        HashSet<int> summonable = [.. db.EntityMCostumeDuplicationExchangePossessionGroup.Select(e => e.CostumeId)];

        Dictionary<int, SummonCostume> costumes = [];
        foreach (EntityMCostume c in db.EntityMCostume)
        {
            bool inCatalog = costumeTerm.TryGetValue(c.CostumeId, out int term);
            costumes[c.CostumeId] = new SummonCostume(c.CostumeId, c.RarityType, c.CharacterId, c.CostumeEmblemAssetId, inCatalog, inCatalog ? termStart.GetValueOrDefault(term) : 0, summonable.Contains(c.CostumeId));
        }

        Dictionary<int, SummonWeapon> weapons = [];
        foreach (EntityMWeapon w in db.EntityMWeapon)
        {
            bool inCatalog = weaponTerm.TryGetValue(w.WeaponId, out int term);
            weapons[w.WeaponId] = new SummonWeapon(w.WeaponId, w.RarityType, w.AttributeType, inCatalog, inCatalog ? termStart.GetValueOrDefault(term) : 0, inCatalog && !evolved.Contains(w.WeaponId) && !w.IsRestrictDiscard);
        }

        Costumes = costumes;
        Weapons = weapons;
        PoolCostumes = [.. costumes.Values.Where(c => c.Rarity >= RarityType.S_RARE && c.Summonable && c.InCatalog).OrderBy(c => c.Id)];
        PoolWeapons = [.. weapons.Values.Where(w => w.Eligible).OrderBy(w => w.Id)];
        MedalByGachaId = db.EntityMGachaMedal.GroupBy(m => m.ShopTransitionGachaId).ToDictionary(g => g.Key, g => g.Last());
        BannerStart = db.EntityMMomBanner.Where(b => b.DestinationDomainType == DomainType.GACHA)
            .GroupBy(b => b.DestinationDomainId).ToDictionary(g => g.Key, g => g.First().StartDatetime);
        ShardAutoConvert = BuildShardAutoConvert(db);
        Materials = db.EntityMMaterial.Select(m => m.MaterialId).ToHashSet();
        ConsumableItems = db.EntityMConsumableItem.Select(c => c.ConsumableItemId).ToHashSet();
    }

    public static SummonItems Build(DarkMasterMemoryDatabase db) => new(db);

    public DarkMasterMemoryDatabase Database => _db;

    public IReadOnlyDictionary<int, SummonCostume> Costumes { get; }

    public IReadOnlyDictionary<int, SummonWeapon> Weapons { get; }

    /// <summary>The costumes a pool can hold: summonable, in the catalog, 3-star or 4-star.</summary>
    public IReadOnlyList<SummonCostume> PoolCostumes { get; }

    /// <summary>The weapons a pool can hold (<see cref="SummonWeapon.Eligible"/>).</summary>
    public IReadOnlyList<SummonWeapon> PoolWeapons { get; }

    public IReadOnlyDictionary<int, EntityMGachaMedal> MedalByGachaId { get; }

    /// <summary>A banner's first <c>m_mom_banner</c> start, by gacha id.</summary>
    public IReadOnlyDictionary<int, long> BannerStart { get; }

    /// <summary>
    /// When a shard's unspent copies convert into Bookmarks, by the shard's consumable id: the master data's own
    /// <c>m_gacha_medal.AutoConvertDatetime</c> (the latest, when two medal rows share a shard).
    /// </summary>
    public IReadOnlyDictionary<int, long> ShardAutoConvert { get; }

    private static Dictionary<int, long> BuildShardAutoConvert(DarkMasterMemoryDatabase db)
    {
        // Two banners can hand out the same shard (Vol. 1 and Vol. 2): it converts after the later date.
        Dictionary<int, long> dates = [];
        foreach (EntityMGachaMedal medal in db.EntityMGachaMedal)
        {
            dates[medal.ConsumableItemId] = Math.Max(dates.GetValueOrDefault(medal.ConsumableItemId), medal.AutoConvertDatetime);
        }

        return dates;
    }

    public IReadOnlySet<int> Materials { get; }

    public IReadOnlySet<int> ConsumableItems { get; }

    /// <summary>
    /// The weapons that have a skill (in any slot, at any level) with a behaviour of the given type: weapon, its skill
    /// group, the skills, their level groups, the skill details, their behaviour groups and the behaviours.
    /// </summary>
    public IReadOnlySet<int> WeaponsWithSkill(SkillBehaviourType type) => _skillWeapons.GetOrAdd(type, t =>
    {
        HashSet<int> behaviours = [.. _db.EntityMSkillBehaviour.Where(b => b.SkillBehaviourType == t).Select(b => b.SkillBehaviourId)];
        HashSet<int> behaviourGroups = [.. _db.EntityMSkillBehaviourGroup.Where(g => behaviours.Contains(g.SkillBehaviourId)).Select(g => g.SkillBehaviourGroupId)];
        HashSet<int> details = [.. _db.EntityMSkillDetail.Where(d => behaviourGroups.Contains(d.SkillBehaviourGroupId)).Select(d => d.SkillDetailId)];
        HashSet<int> levelGroups = [.. _db.EntityMSkillLevelGroup.Where(l => details.Contains(l.SkillDetailId)).Select(l => l.SkillLevelGroupId)];
        HashSet<int> skills = [.. _db.EntityMSkill.Where(s => levelGroups.Contains(s.SkillLevelGroupId)).Select(s => s.SkillId)];
        HashSet<int> skillGroups = [.. _db.EntityMWeaponSkillGroup.Where(g => skills.Contains(g.SkillId)).Select(g => g.WeaponSkillGroupId)];
        return _db.EntityMWeapon.Where(w => skillGroups.Contains(w.WeaponSkillGroupId)).Select(w => w.WeaponId).ToHashSet();
    });

    /// <summary>The rarity of a costume or weapon, or null when it doesn't exist.</summary>
    public RarityType? RarityOf(PossessionType type, int id) => type switch
    {
        PossessionType.COSTUME => Costumes.TryGetValue(id, out SummonCostume? c) ? c.Rarity : null,
        PossessionType.WEAPON => Weapons.TryGetValue(id, out SummonWeapon? w) ? w.Rarity : null,
        _ => null
    };

    /// <summary>Whether a possession (costume, weapon, material or consumable) exists; other kinds aren't checked.</summary>
    public bool PossessionExists(PossessionType type, int id) => type switch
    {
        PossessionType.COSTUME => Costumes.ContainsKey(id),
        PossessionType.WEAPON => Weapons.ContainsKey(id),
        PossessionType.MATERIAL => Materials.Contains(id),
        PossessionType.CONSUMABLE_ITEM => ConsumableItems.Contains(id),
        _ => true
    };
}
