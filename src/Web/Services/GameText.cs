using MariesWonderland.Configuration;
using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using Microsoft.Extensions.Options;
using System.Collections.Frozen;
using System.Text;

namespace MariesWonderland.Web.Services;

/// <summary>
/// The game's English text (<c>all_localizations.txt</c>, <c>key:value</c> lines, UTF-16), for showing names in the
/// admin tool. Set <c>Server:Paths:Localization</c> to the file; without it, names fall back to ids.
/// </summary>
public sealed class GameText(IOptions<ServerOptions> options, ILogger<GameText> logger)
{
    private readonly Lazy<FrozenDictionary<string, string>> _text = new(() => LoadLocalization(options.Value.Paths.Localization, logger));

    public bool IsAvailable => _text.Value.Count > 0;

    public string? GetText(string key) => _text.Value.GetValueOrDefault(key);

    private static FrozenDictionary<string, string> LoadLocalization(string path, ILogger logger)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            if (!string.IsNullOrEmpty(path))
            {
                logger.LogWarning("Localization file {Path} not found; the admin tool shows ids instead of names", path);
            }
            return FrozenDictionary<string, string>.Empty;
        }

        Dictionary<string, string> text = [];
        // The BOM picks UTF-16; files without one are read as UTF-8.
        foreach (string line in File.ReadLines(path, Encoding.UTF8))
        {
            int colon = line.IndexOf(':');
            if (colon > 0)
            {
                // Line breaks in the text are written as a literal backslash-n.
                text.TryAdd(line[..colon], line[(colon + 1)..].Replace(@"\n", " ").Trim());
            }
        }
        return text.ToFrozenDictionary();
    }

    public string CostumeName(DarkMasterMemoryDatabase masterDb, int costumeId)
    {
        EntityMCostume? costume = masterDb.EntityMCostume.FindByKey(costumeId);
        if (costume == null)
        {
            return $"Costume {costumeId}";
        }

        string prefix = costume.CostumeAssetCategoryType == CostumeAssetCategoryType.ENEMY ? "mt" : "ch";
        string? name = GetText($"costume.name.{prefix}{costume.ActorSkeletonId:D3}{costume.AssetVariationId:D3}");
        string? character = GetText($"character.name.{costume.CharacterId}");
        return (character, name) switch
        {
            (null, null) => $"Costume {costumeId}",
            (null, _) => name!,
            (_, null) => $"{character} ({costumeId})",
            _ => $"{character}: {name}",
        };
    }

    public string WeaponName(DarkMasterMemoryDatabase masterDb, int weaponId)
    {
        EntityMWeapon? weapon = masterDb.EntityMWeapon.FindByKey(weaponId);
        string? name = weapon == null ? null : GetText($"weapon.name.wp{(int)weapon.WeaponType:D3}{weapon.AssetVariationId:D3}.1");
        return name is null or "-" ? $"Weapon {weaponId}" : name;
    }

    public string CompanionName(DarkMasterMemoryDatabase masterDb, int companionId)
    {
        EntityMCompanion? companion = masterDb.EntityMCompanion.FindByKey(companionId);
        string? name = companion == null ? null : GetText($"companion.name.cm{companion.ActorSkeletonId:D3}{companion.AssetVariationId:D3}");
        return name ?? $"Companion {companionId}";
    }

    public string MaterialName(int materialId) => GetText($"material.name.{materialId}") ?? $"Material {materialId}";

    public string ConsumableName(DarkMasterMemoryDatabase masterDb, int consumableItemId)
    {
        EntityMConsumableItem? item = masterDb.EntityMConsumableItem.FindByKey(consumableItemId);
        string? name = item == null ? null : GetText($"consumable_item.name.{item.AssetCategoryId * 1000 + item.AssetVariationId}");
        return name ?? $"Item {consumableItemId}";
    }

    public string ImportantItemName(DarkMasterMemoryDatabase masterDb, int importantItemId)
    {
        EntityMImportantItem? item = masterDb.EntityMImportantItem.FindByKey(importantItemId);
        return GetText($"important_item.name.{item?.NameImportantItemTextId ?? importantItemId}") ?? $"Important item {importantItemId}";
    }

    public string EventChapterName(EntityMEventQuestChapter chapter)
        => GetText($"quest.event.chapter_title.{chapter.NameEventQuestTextId}") ?? $"Event chapter {chapter.EventQuestChapterId}";

    public string ShopName(EntityMShop shop) => GetText($"shop.name.{shop.NameShopTextId}") ?? $"Shop {shop.ShopId}";

    /// <summary>The name of anything a gift or reward can be.</summary>
    public string PossessionName(DarkMasterMemoryDatabase masterDb, PossessionType type, int id) => type switch
    {
        PossessionType.COSTUME => CostumeName(masterDb, id),
        PossessionType.WEAPON => WeaponName(masterDb, id),
        PossessionType.COMPANION => CompanionName(masterDb, id),
        PossessionType.MATERIAL => MaterialName(id),
        PossessionType.CONSUMABLE_ITEM => ConsumableName(masterDb, id),
        PossessionType.IMPORTANT_ITEM => ImportantItemName(masterDb, id),
        PossessionType.PAID_GEM => "Paid gems",
        PossessionType.FREE_GEM => "Gems",
        _ => $"{type} {id}",
    };

    /// <summary>Everything of one possession type an administrator can grant, by name.</summary>
    public IReadOnlyList<(int Id, string Name)> GrantableItems(DarkMasterMemoryDatabase masterDb, PossessionType type) => type switch
    {
        PossessionType.COSTUME => [.. masterDb.EntityMCostume.Where(c => c.CostumeAssetCategoryType == CostumeAssetCategoryType.NORMAL)
            .Select(c => (c.CostumeId, CostumeName(masterDb, c.CostumeId))).OrderBy(c => c.Item2)],
        PossessionType.WEAPON => [.. masterDb.EntityMWeapon.Where(w => w.WeaponCategoryType == 1)
            .Select(w => (w.WeaponId, WeaponName(masterDb, w.WeaponId))).OrderBy(w => w.Item2)],
        PossessionType.COMPANION => [.. masterDb.EntityMCompanion.Select(c => (c.CompanionId, CompanionName(masterDb, c.CompanionId))).OrderBy(c => c.Item2)],
        PossessionType.MATERIAL => [.. masterDb.EntityMMaterial.Select(m => (m.MaterialId, MaterialName(m.MaterialId))).OrderBy(m => m.Item2)],
        PossessionType.CONSUMABLE_ITEM => [.. masterDb.EntityMConsumableItem.Select(c => (c.ConsumableItemId, ConsumableName(masterDb, c.ConsumableItemId))).OrderBy(c => c.Item2)],
        PossessionType.IMPORTANT_ITEM => [.. masterDb.EntityMImportantItem.Select(i => (i.ImportantItemId, ImportantItemName(masterDb, i.ImportantItemId))).OrderBy(i => i.Item2)],
        PossessionType.PAID_GEM or PossessionType.FREE_GEM => [(0, PossessionName(masterDb, type, 0))],
        _ => [],
    };
}
