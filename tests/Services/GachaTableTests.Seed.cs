using MariesWonderland.Configuration;
using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Gacha;
using MariesWonderland.Summons;
using MariesWonderland.Tests.Infrastructure;
using MariesWonderland.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using GachaServiceImpl = MariesWonderland.Services.GachaService;

namespace MariesWonderland.Tests.Services;

/// <summary>The seed file: parsing, export, imported presets and summon ids used twice.</summary>
public partial class GachaTableTests
{
    [Fact]
    public void Parse_ReadsProfilesPhasePresetsRulesAndExclusiveTiers()
    {
        GachaTable table = GachaSeed.ParseSeedJson("""
            {
              "profiles": { "boosted": { "title": "x1.5", "tiers": [ { "rarity": "SS_RARE", "kind": "COSTUME", "weight": 3 }, { "rarity": "RARE", "kind": "WEAPON", "weight": 97 } ] } },
              "phasePresets": { "freeDaily": [ { "slot": 2, "kind": "MULTI", "priceType": "GEM", "price": 0, "draws": 10, "limitScope": "PER_DAY", "limit": 1 } ] },
              "banners": [
                { "gachaId": 7, "profile": "boosted", "phasePreset": "freeDaily", "rules": [ { "series": [ 6 ], "rarity": "SS_RARE", "exclusive": true } ] },
                { "gachaId": 8, "featured": [ { "type": "WEAPON", "id": 1, "share": 0.5 }, { "type": "COSTUME", "id": 2, "share": 0.5 } ], "exclusive": [ { "rarity": "SS_RARE", "kind": "COSTUME" } ] }
              ]
            }
            """);

        BannerSetup seven = table.FindSetup(7)!;
        Assert.Equal("x1.5", seven.Profile.Title);
        PhaseSetup daily = Assert.Single(seven.Phases);
        Assert.Equal((LimitScope.PER_DAY, 1, true), (daily.LimitScope, daily.EffectiveLimit, daily.LastSlot));
        Assert.Contains(new TierKey(RarityType.SS_RARE, TierKind.COSTUME), seven.AllExclusiveTiers);

        BannerSetup eight = table.FindSetup(8)!;
        Assert.Equal(PhasePresets.Regular, eight.Phases);
        // The default slide order: costumes first.
        Assert.Equal([2, 1], eight.Featured.Select(f => f.PromotionOrder));
        Assert.Same(GachaTable.Standard, eight.Profile);
    }

    [Fact]
    public void Parse_RejectsWhatCannotWork()
    {
        static string BannerJson(string body) => "{\"banners\":[{\"gachaId\":1," + body + "}]}";
        static string PhasesJson(string phases) => BannerJson("\"phases\":[" + phases + "]");

        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(BannerJson("\"profile\":\"nope\"")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(BannerJson("\"featured\":[{\"type\":\"COSTUME\",\"id\":1,\"share\":1.5}]")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(BannerJson("\"weaponAttribute\":\"FIRE\",\"weaponSkillBehaviour\":\"RECOVERY\"")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(BannerJson("\"guarantee\":{\"rarity\":\"SS_RARE\",\"from\":\"FEATURED\"},\"featured\":[{\"type\":\"COSTUME\",\"id\":1,\"share\":0.5}]")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(BannerJson("\"rules\":[{\"rarity\":\"SS_RARE\",\"exclusive\":true}]")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(PhasesJson("")));                                                                                                 // no phase
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(PhasesJson("{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10},{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10}")));    // a slot twice
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(PhasesJson("{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10,\"limitScope\":\"TOTAL\"}")));            // a limit of nothing
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(PhasesJson("{\"slot\":4,\"kind\":\"MULTI\",\"priceType\":\"CONSUMABLE_ITEM\",\"price\":1,\"draws\":10}")));                    // an item price without the item
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(PhasesJson("{\"slot\":5,\"kind\":\"FIRST_FREE\",\"priceType\":\"GEM\",\"price\":100,\"draws\":10,\"limitScope\":\"ONCE\"}")));  // a free 10x that costs
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(PhasesJson(
            "{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10,\"limitScope\":\"TOTAL\",\"limit\":5},{\"slot\":4,\"kind\":\"MULTI\",\"priceType\":\"CONSUMABLE_ITEM\",\"priceId\":1003,\"price\":1,\"draws\":10}")));  // one counter, two limits
        string step = "{\"kind\":\"MULTI\",\"priceType\":\"PAID_GEM\",\"price\":3000,\"draws\":10";
        InvalidDataException stepClash = Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson("{\"banners\":[{\"gachaId\":10,\"stepUp\":true,\"phases\":[" + step + ",\"slot\":1}," + step + ",\"slot\":2}," + step + ",\"slot\":3}]},{\"gachaId\":12}]}"));
        Assert.Contains("step-up 10", stepClash.Message);                                                                                                                       // 12 is step 3 of step-up 10

        GachaTable ok = GachaSeed.ParseSeedJson(PhasesJson("{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":0,\"draws\":10,\"limitScope\":\"PER_DAY\",\"limit\":1}"));
        Assert.Equal(1, ok.FindSetup(1)!.Phases.Single().EffectiveLimit);
    }

    [Fact]
    public void Parse_ReadsTheGuarantee_OfTheBannerAndOfAPhase_AndRefusesOneThatCannotWork()
    {
        static string SeedFileJson(string banner) => "{\"banners\":[{\"gachaId\":1,\"featured\":[{\"type\":\"COSTUME\",\"id\":5,\"share\":0.5}]," + banner + "}]}";
        string steps = "\"stepUp\":true,\"listing\":{\"asset\":\"step_up\"},\"phases\":[{\"slot\":1,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10},"
            + "{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10,\"guarantee\":{\"rarity\":\"SS_RARE\",\"kind\":\"COSTUME\",\"from\":\"FEATURED\"}}]";

        BannerSetup plain = GachaSeed.ParseSeedJson(SeedFileJson("\"title\":\"x\"")).FindSetup(1)!;
        Assert.Equal(SlotGuarantee.ThreeStar, plain.Guarantee);
        Assert.True(plain.BoostOtherSlots);

        BannerSetup banner = GachaSeed.ParseSeedJson(SeedFileJson("\"guarantee\":{\"rarity\":\"SS_RARE\",\"kind\":\"COSTUME\",\"from\":\"FEATURED\"},\"boostOtherSlots\":false")).FindSetup(1)!;
        Assert.Equal(new SlotGuarantee(RarityType.SS_RARE, TierKind.COSTUME, GuaranteeSource.FEATURED), banner.Guarantee);
        Assert.False(banner.BoostOtherSlots);
        Assert.Equal(banner.Guarantee, banner.Phases.Single(p => p.Slot == 2).GuaranteeOn(banner));
        Assert.Null(banner.Phases.Single(p => p.Slot == 1).GuaranteeOn(banner));   // a single summon isn't held

        BannerSetup stepUp = GachaSeed.ParseSeedJson(SeedFileJson(steps)).FindSetup(1)!;
        Assert.Equal(SlotGuarantee.ThreeStar, stepUp.Phases[0].GuaranteeOn(stepUp));
        Assert.Equal(GuaranteeSource.FEATURED, stepUp.Phases[1].GuaranteeOn(stepUp)!.From);

        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(SeedFileJson("\"guarantee\":{\"rarity\":\"SS_RARE\",\"from\":\"FEATURED\"}")));                   // featured, but of any kind
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson(SeedFileJson("\"guarantee\":{\"rarity\":\"SS_RARE\",\"kind\":\"COSTUME\",\"from\":\"RULES\"}")));  // the rules' costumes, without a rule
        Assert.Throws<InvalidDataException>(() => GachaSeed.ParseSeedJson("{\"profiles\":{\"weapons\":{\"tiers\":[{\"rarity\":\"RARE\",\"kind\":\"WEAPON\",\"weight\":1}]}},\"banners\":[{\"gachaId\":1,\"profile\":\"weapons\",\"guarantee\":{\"rarity\":\"SS_RARE\"}}]}"));  // no tier to land on
    }

    [Fact]
    public void Export_RoundTripsABanner()
    {
        GachaTable table = GachaSeed.LoadSeedFile(GachaSeed.DefaultPath);
        foreach (BannerSetup banner in table.All)
        {
            GachaTable back = GachaSeed.ParseSeedJson(GachaSeed.ExportBanner(banner, table));
            Assert.Equal(GachaSeed.CanonicalJson(banner), GachaSeed.CanonicalJson(back.FindSetup(banner.GachaId)!));
        }

        // The whole seed writes back to the same tables.
        GachaTable rewritten = GachaSeed.ParseSeedJson(GachaSeed.SerializeFile(GachaSeed.ToFile(table)));
        Assert.Equal(table.All.Select(GachaSeed.CanonicalJson).Order(), rewritten.All.Select(GachaSeed.CanonicalJson).Order());
    }

    [Fact]
    public void CheckIds_RefusesASummonIdUsedTwice_ByBannersStepsAndBoxSummons()
    {
        PhaseSetup StepPhase(int slot) => new(slot, PhaseKind.MULTI, PriceType.GEM, 0, 3000, 3000, 10);
        BannerSetup stepUp = new() { GachaId = 100, StepUp = true, Phases = [StepPhase(1), StepPhase(2), StepPhase(3)] };
        BannerSetup onAStep = new() { GachaId = 102 };
        BannerSetup onABox = new() { GachaId = 500 };
        BannerSetup stepsOnABox = new() { GachaId = 600, StepUp = true, Phases = [StepPhase(1), StepPhase(2)] };
        BannerSetup fine = new() { GachaId = 103 };

        List<(int GachaId, string Message)> errors = GachaSeed.CheckIds([stepUp, onAStep, onABox, stepsOnABox, fine, fine], [500, 601]);

        Assert.Contains(errors, e => e.GachaId == 102 && e.Message.Contains("a step of step-up 100"));
        Assert.Contains(errors, e => e.GachaId == 100 && e.Message.Contains("banner 102"));
        Assert.Contains(errors, e => e.GachaId == 500 && e.Message.Contains("box summon"));
        Assert.Contains(errors, e => e.GachaId == 600 && e.Message.Contains("Step 2 of step-up 600") && e.Message.Contains("box summon 601"));
        Assert.Contains(errors, e => e.GachaId == 103 && e.Message.Contains("listed twice"));
        Assert.Equal(5, errors.Count);
    }

    [Fact]
    public void MergePresets_ReusesAnIdenticalPreset_AndRenamesADifferentOneWithTheSameName()
    {
        RateProfile ours = new("boosted", [new RateTier(RarityType.SS_RARE, TierKind.COSTUME, 3), new RateTier(RarityType.RARE, TierKind.WEAPON, 97)]);
        RateProfile oursTaken = ours with { Name = "boosted (1)" };
        Dictionary<string, RateProfile> existing = new() { ["standard"] = GachaTable.Standard, ["boosted"] = ours, ["boosted (1)"] = oursTaken with { Tiers = [new RateTier(RarityType.RARE, TierKind.WEAPON, 1)] } };

        static string SeedFileJson(string weight) => "{\"profiles\":{\"boosted\":{\"tiers\":[{\"rarity\":\"SS_RARE\",\"kind\":\"COSTUME\",\"weight\":" + weight + "},{\"rarity\":\"RARE\",\"kind\":\"WEAPON\",\"weight\":97}]}},"
            + "\"banners\":[{\"gachaId\":7,\"profile\":\"boosted\"},{\"gachaId\":8}]}";

        (List<RateProfile> same, List<BannerSetup> sameBanners) = GachaSeed.MergePresets(existing, GachaSeed.ParseSeedJson(SeedFileJson("3")), ["boosted"]);
        Assert.Empty(same);
        Assert.Same(ours, sameBanners.Single(b => b.GachaId == 7).Profile);
        Assert.Same(GachaTable.Standard, sameBanners.Single(b => b.GachaId == 8).Profile);

        (List<RateProfile> different, List<BannerSetup> renamedBanners) = GachaSeed.MergePresets(existing, GachaSeed.ParseSeedJson(SeedFileJson("5")), ["boosted"]);
        RateProfile renamed = Assert.Single(different);
        Assert.Equal("boosted (2)", renamed.Name);
        Assert.Equal(5, renamed.Tiers[0].Weight);
        Assert.Equal("boosted (2)", renamedBanners.Single(b => b.GachaId == 7).Profile.Name);
    }
}
