using MariesWonderland.Accounts;
using MariesWonderland.Data;
using MariesWonderland.Models.Type;
using MariesWonderland.Summons;

namespace MariesWonderland.Web.Services;

/// <summary>
/// What the banner admin pages do: validate a setup against the current master data, general pool and pairing, preview
/// its effective rates, save it (refused with errors) with an audit entry of what changed, reset, import and export in
/// the seed's JSON shape.
/// </summary>
public sealed class GachaBannerEditor(GachaBannerStore store, GachaCatalogProvider catalogs, MasterDataHolder masterData, AccountStore accounts, GameText text)
{
    public GachaBannerStore Store => store;

    public GachaTable Current => store.Banners.Current;

    public DarkMasterMemoryDatabase MasterDb => masterData.Current.Database;

    public SummonItems Items => catalogs.ItemsFor(MasterDb);

    /// <summary>Every problem of a setup (errors keep it from being saved).</summary>
    public List<GachaProblem> Validate(BannerSetup setup)
    {
        List<GachaProblem> problems = GachaCatalog.Validate(Items, setup, catalogs.GeneralPool.Current, catalogs.Pairs.Current, Current.Profiles);
        HashSet<string> presets = [.. Current.Profiles.Keys, setup.Profile.Name];
        problems.AddRange(GachaSeed.CheckPhaseProfiles(setup, presets).Select(m => new GachaProblem(setup.GachaId, true, m)));

        // Its summon ids (and its steps') against every other banner and the box summons.
        List<BannerSetup> table = [.. Current.All.Where(b => b.GachaId != setup.GachaId), setup];
        problems.AddRange(GachaSeed.CheckIds(table, masterData.Current.BoxSummons.All.Select(b => b.GachaId))
            .Where(e => e.GachaId == setup.GachaId).Select(e => new GachaProblem(setup.GachaId, true, e.Message)));
        return problems;
    }

    /// <summary>
    /// The setup's effective odds per tier and per item, with the pools it would have; for a step-up, those of one step
    /// (<paramref name="slot"/>, its own preset, element, "featured only" pools and held slot), the way the draw rolls it.
    /// </summary>
    public (List<GachaCatalog.TierRate> Tiers, List<GachaCatalog.ItemRate> Items) Preview(BannerSetup setup, int? slot = null)
    {
        PricePhase? phase = setup.Phases.FirstOrDefault(p => p.Slot == slot) is { } step ? GachaCatalog.PhaseOf(setup.GachaId, step, setup, Current.Profiles) : null;
        BannerSetup built = GachaCatalog.ForPhase(setup, phase?.WeaponAttribute, phase?.FeaturedOnly ?? false);
        BannerPools pools = GachaCatalog.BuildPools(Items, built, setup.Listing?.Start ?? Items.BannerStart.GetValueOrDefault(setup.GachaId), catalogs.GeneralPool.Current, catalogs.Pairs.Current);
        return GachaCatalog.RatesOf(setup, phase, pools);
    }

    /// <summary>The problems of every banner, for the list.</summary>
    public Dictionary<int, List<GachaProblem>> ProblemsByBanner()
        => Current.All.ToDictionary(b => b.GachaId, Validate);

    /// <summary>The banner's master data dates (0 when it has no banner row).</summary>
    public (long Start, long End) Dates(int gachaId)
    {
        Models.Entities.EntityMMomBanner? row = MasterDb.EntityMMomBanner.FirstOrDefault(b => b.DestinationDomainType == DomainType.GACHA && b.DestinationDomainId == gachaId);
        return (row?.StartDatetime ?? 0, row?.EndDatetime ?? 0);
    }

    public void Save(BannerSetup setup, string admin)
    {
        List<GachaProblem> errors = [.. Validate(setup).Where(p => p.IsError)];
        if (errors.Count > 0)
        {
            throw new InvalidDataException(string.Join(" ", errors.Select(e => e.Message)));
        }

        BannerSetup? before = Current.Find(setup.GachaId);
        store.Save(setup, admin);
        accounts.Audit(admin, "gacha.banner", $"banner {setup.GachaId}", Change(before, setup));
    }

    public void Reset(int gachaId, BannerPart? part, string admin)
    {
        BannerSetup? before = Current.Find(gachaId);
        store.Reset(gachaId, part);
        accounts.Audit(admin, "gacha.banner-reset", $"banner {gachaId}", $"{(part == null ? "everything" : part.ToString())}: {Change(before, Current.Find(gachaId))}");
    }

    public void SavePreset(RateProfile profile, string admin)
    {
        RateProfile? before = Current.Profiles.GetValueOrDefault(profile.Name);
        store.SavePreset(profile, admin);
        accounts.Audit(admin, "gacha.preset", profile.Name, $"before {Describe(before)}; after {Describe(profile)}");
    }

    public void ApplyPreset(string key, IReadOnlyCollection<int> gachaIds, string admin)
    {
        store.ApplyPreset(key, gachaIds, admin);
        accounts.Audit(admin, "gacha.preset-apply", key, $"banners {string.Join(", ", gachaIds)}");
    }

    /// <summary>Saves the banners (and missing presets) of a file in the seed shape; every banner is validated first, none is saved when one fails.</summary>
    public int Import(string json, string admin)
    {
        GachaTable file = GachaSeed.Parse(json, "the imported file");
        HashSet<string> defined = [.. (System.Text.Json.JsonSerializer.Deserialize<GachaFile>(json, GachaSeed.JsonOptions)?.Profiles ?? []).Keys];

        // An imported preset whose name the server already uses for a different table is saved as "name (1)", "name (2)"...
        (List<RateProfile> presets, List<BannerSetup> banners) = GachaSeed.MergePresets(Current.Profiles, file, defined);
        List<string> errors = [.. banners.SelectMany(b => Validate(b).Where(p => p.IsError).Select(p => p.ToString()))];
        if (errors.Count > 0)
        {
            throw new InvalidDataException(string.Join(" ", errors));
        }

        foreach (RateProfile profile in presets)
        {
            SavePreset(profile, admin);
        }

        foreach (BannerSetup banner in banners)
        {
            Save(banner, admin);
        }

        return banners.Count;
    }

    public string Export(int gachaId) => GachaSeed.Export(Current.SetupOf(gachaId), Current);

    public string ExportAll() => GachaSeed.Serialize(GachaSeed.ToFile(Current));

    public string Name(PossessionType type, int id) => text.Possession(MasterDb, type, id);

    private static string Change(BannerSetup? before, BannerSetup? after)
    {
        if (before == null || after == null)
        {
            return before == null ? $"added: {Compact(after)}" : $"removed: {Compact(before)}";
        }

        List<BannerPart> parts = [.. Enum.GetValues<BannerPart>().Where(part => GachaSeed.Canonical(GachaBannerStore.Take(part, after, before)) != GachaSeed.Canonical(before))];
        return parts.Count == 0 ? "no change" : $"changed {string.Join(", ", parts)}; before {Compact(before)}; after {Compact(after)}";
    }

    private static string Compact(BannerSetup? setup) => setup == null ? "—" : System.Text.Json.JsonSerializer.Serialize(BannerDto.From(setup, new Dictionary<string, IReadOnlyList<PhaseSetup>>()), CompactOptions);

    private static string Describe(RateProfile? profile)
        => profile == null ? "—" : $"{string.Join(", ", profile.Tiers.Select(t => $"{t.Rarity} {t.Kind} {t.Weight}"))}, last slot {profile.LastSlot?.ToString() ?? "none"} {profile.LastSlotKind}";

    private static readonly System.Text.Json.JsonSerializerOptions CompactOptions = new(GachaSeed.JsonOptions) { WriteIndented = false };
}
