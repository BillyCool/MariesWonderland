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
    public List<GachaProblem> ValidateBanner(BannerSetup setup)
    {
        List<GachaProblem> problems = GachaCatalog.ValidateBanner(Items, setup, catalogs.GeneralPool.Current, catalogs.Pairs.Current, Current.Profiles);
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
    public (List<GachaCatalog.TierRate> Tiers, List<GachaCatalog.ItemRate> Items) PreviewRates(BannerSetup setup, int? slot = null)
    {
        PricePhase? phase = setup.Phases.FirstOrDefault(p => p.Slot == slot) is { } step ? GachaCatalog.PhaseOf(setup.GachaId, step, setup, Current.Profiles) : null;
        BannerSetup built = GachaCatalog.ForPhase(setup, phase?.WeaponAttribute, phase?.FeaturedOnly ?? false);
        BannerPools pools = GachaCatalog.BuildPools(Items, built, setup.Listing?.Start ?? Items.BannerStart.GetValueOrDefault(setup.GachaId), catalogs.GeneralPool.Current, catalogs.Pairs.Current);
        return GachaCatalog.RatesOf(setup, phase, pools);
    }

    /// <summary>The problems of every banner, for the list.</summary>
    public Dictionary<int, List<GachaProblem>> ProblemsByBanner()
        => Current.All.ToDictionary(b => b.GachaId, ValidateBanner);

    /// <summary>The banner's master data dates (0 when it has no banner row).</summary>
    public (long Start, long End) MasterDates(int gachaId)
    {
        Models.Entities.EntityMMomBanner? row = MasterDb.EntityMMomBanner.FirstOrDefault(b => b.DestinationDomainType == DomainType.GACHA && b.DestinationDomainId == gachaId);
        return (row?.StartDatetime ?? 0, row?.EndDatetime ?? 0);
    }

    public void SaveBanner(BannerSetup setup, string admin)
    {
        List<GachaProblem> errors = [.. ValidateBanner(setup).Where(p => p.IsError)];
        if (errors.Count > 0)
        {
            throw new InvalidDataException(string.Join(" ", errors.Select(e => e.Message)));
        }

        BannerSetup? before = Current.FindSetup(setup.GachaId);
        store.SaveBanner(setup, admin);
        accounts.WriteAuditEntry(admin, "gacha.banner", $"banner {setup.GachaId}", DescribeChange(before, setup));
    }

    public void ResetBanner(int gachaId, BannerPart? part, string admin)
    {
        BannerSetup? before = Current.FindSetup(gachaId);
        store.ResetBannerToSeed(gachaId, part);
        accounts.WriteAuditEntry(admin, "gacha.banner-reset", $"banner {gachaId}", $"{(part == null ? "everything" : part.ToString())}: {DescribeChange(before, Current.FindSetup(gachaId))}");
    }

    public void SavePreset(RateProfile profile, string admin)
    {
        RateProfile? before = Current.Profiles.GetValueOrDefault(profile.Name);
        store.SavePreset(profile, admin);
        accounts.WriteAuditEntry(admin, "gacha.preset", profile.Name, $"before {DescribeProfile(before)}; after {DescribeProfile(profile)}");
    }

    public void ApplyPreset(string key, IReadOnlyCollection<int> gachaIds, string admin)
    {
        store.ApplyPreset(key, gachaIds, admin);
        accounts.WriteAuditEntry(admin, "gacha.preset-apply", key, $"banners {string.Join(", ", gachaIds)}");
    }

    /// <summary>Saves the banners (and missing presets) of a file in the seed shape; every banner is validated first, none is saved when one fails.</summary>
    public int ImportBanners(string json, string admin)
    {
        GachaTable file = GachaSeed.ParseSeedJson(json, "the imported file");
        HashSet<string> defined = [.. (System.Text.Json.JsonSerializer.Deserialize<GachaFile>(json, GachaSeed.JsonOptions)?.Profiles ?? []).Keys];

        // An imported preset whose name the server already uses for a different table is saved as "name (1)", "name (2)"...
        (List<RateProfile> presets, List<BannerSetup> banners) = GachaSeed.MergePresets(Current.Profiles, file, defined);
        List<string> errors = [.. banners.SelectMany(b => ValidateBanner(b).Where(p => p.IsError).Select(p => p.ToString()))];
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
            SaveBanner(banner, admin);
        }

        return banners.Count;
    }

    public string ExportBanner(int gachaId) => GachaSeed.ExportBanner(Current.SetupOf(gachaId), Current);

    public string ExportAll() => GachaSeed.SerializeFile(GachaSeed.ToFile(Current));

    public string PossessionName(PossessionType type, int id) => text.PossessionName(MasterDb, type, id);

    private static string DescribeChange(BannerSetup? before, BannerSetup? after)
    {
        if (before == null || after == null)
        {
            return before == null ? $"added: {CompactJson(after)}" : $"removed: {CompactJson(before)}";
        }

        List<BannerPart> parts = [.. Enum.GetValues<BannerPart>().Where(part => GachaSeed.CanonicalJson(GachaBannerStore.CopyPart(part, after, before)) != GachaSeed.CanonicalJson(before))];
        return parts.Count == 0 ? "no change" : $"changed {string.Join(", ", parts)}; before {CompactJson(before)}; after {CompactJson(after)}";
    }

    private static string CompactJson(BannerSetup? setup) => setup == null ? "—" : System.Text.Json.JsonSerializer.Serialize(BannerDto.From(setup, new Dictionary<string, IReadOnlyList<PhaseSetup>>()), CompactOptions);

    private static string DescribeProfile(RateProfile? profile)
        => profile == null ? "—" : string.Join(", ", profile.Tiers.Select(t => $"{t.Rarity} {t.Kind} {t.Weight}"));

    private static readonly System.Text.Json.JsonSerializerOptions CompactOptions = new(GachaSeed.JsonOptions) { WriteIndented = false };
}
