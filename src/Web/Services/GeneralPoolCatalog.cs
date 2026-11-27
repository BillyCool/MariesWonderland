using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Summons;

namespace MariesWonderland.Web.Services;

/// <summary>One costume or weapon the general pool admin screen lists. <see cref="PairedWeaponName"/> is set for a costume.</summary>
public sealed record GeneralPoolItem(PossessionType Type, int Id, string Name, RarityType Rarity, DateTimeOffset? Released, string? PairedWeaponName);

/// <summary>
/// Everything a banner's general pool can hold, for the admin screen: the summonable costumes (4-star and 3-star, with
/// the weapon that comes with each) and the weapons that come with no costume (not evolved, not restricted).
/// </summary>
public sealed class GeneralPoolCatalog(GameText text, CostumeWeaponPairs pairs)
{
    public List<GeneralPoolItem> BuildItems(DarkMasterMemoryDatabase db)
    {
        Dictionary<int, long> termStart = db.EntityMCatalogTerm.ToDictionary(t => t.CatalogTermId, t => t.StartDatetime);
        DateTimeOffset? ReleaseDateOf(int termId) => termStart.TryGetValue(termId, out long ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
        Dictionary<int, int> costumeTerm = db.EntityMCatalogCostume.GroupBy(c => c.CostumeId).ToDictionary(g => g.Key, g => g.First().CatalogTermId);
        Dictionary<int, int> weaponTerm = db.EntityMCatalogWeapon.GroupBy(c => c.WeaponId).ToDictionary(g => g.Key, g => g.First().CatalogTermId);

        // A costume's weapon: the one pairing every gacha path uses.
        CostumeWeaponPairs.Snapshot pairing = pairs.Current;
        IReadOnlyDictionary<int, int> pair = pairing.CostumeToWeapon;

        HashSet<int> evolved = [];
        foreach (IGrouping<int, EntityMWeaponEvolutionGroup> chain in db.EntityMWeaponEvolutionGroup.GroupBy(r => r.WeaponEvolutionGroupId))
        {
            evolved.UnionWith(chain.OrderBy(r => r.EvolutionOrder).Skip(1).Select(r => r.WeaponId));
        }

        HashSet<int> summonable = [.. db.EntityMCostumeDuplicationExchangePossessionGroup.Select(e => e.CostumeId)];
        HashSet<int> pairedWeapons = [.. pairing.WeaponToCostume.Keys];
        List<GeneralPoolItem> items = [];
        foreach (EntityMCostume costume in db.EntityMCostume)
        {
            if (costume.RarityType < RarityType.S_RARE || !summonable.Contains(costume.CostumeId) || !costumeTerm.TryGetValue(costume.CostumeId, out int termId))
            {
                continue;
            }

            string? weapon = pair.TryGetValue(costume.CostumeId, out int weaponId) ? text.WeaponName(db, weaponId) : null;
            items.Add(new GeneralPoolItem(PossessionType.COSTUME, costume.CostumeId, text.CostumeName(db, costume.CostumeId), costume.RarityType, ReleaseDateOf(termId), weapon));
        }

        foreach (EntityMWeapon weapon in db.EntityMWeapon)
        {
            if (weapon.RarityType is < RarityType.RARE or >= RarityType.LEGEND || weapon.IsRestrictDiscard || evolved.Contains(weapon.WeaponId)
                || pairedWeapons.Contains(weapon.WeaponId) || !weaponTerm.TryGetValue(weapon.WeaponId, out int termId))
            {
                continue;
            }

            items.Add(new GeneralPoolItem(PossessionType.WEAPON, weapon.WeaponId, text.WeaponName(db, weapon.WeaponId), weapon.RarityType, ReleaseDateOf(termId), null));
        }

        return items;
    }
}
