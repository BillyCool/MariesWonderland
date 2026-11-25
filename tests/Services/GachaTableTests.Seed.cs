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
        GachaTable table = GachaSeed.Parse("""
            {
              "profiles": { "boosted": { "title": "x1.5", "tiers": [ { "rarity": "SS_RARE", "kind": "COSTUME", "weight": 3 }, { "rarity": "RARE", "kind": "WEAPON", "weight": 97 } ], "lastSlot": "SS_RARE" } },
              "phasePresets": { "freeDaily": [ { "slot": 2, "kind": "MULTI", "priceType": "GEM", "price": 0, "draws": 10, "limitScope": "PER_DAY", "limit": 1 } ] },
              "banners": [
                { "gachaId": 7, "profile": "boosted", "phasePreset": "freeDaily", "rules": [ { "series": [ 6 ], "rarity": "SS_RARE", "exclusive": true } ] },
                { "gachaId": 8, "featured": [ { "type": "WEAPON", "id": 1, "share": 0.5 }, { "type": "COSTUME", "id": 2, "share": 0.5 } ], "exclusive": [ { "rarity": "SS_RARE", "kind": "COSTUME" } ] }
              ]
            }
            """);

        BannerSetup seven = table.Find(7)!;
        Assert.Equal("x1.5", seven.Profile.Title);
        PhaseSetup daily = Assert.Single(seven.Phases);
        Assert.Equal((LimitScope.PER_DAY, 1, true), (daily.LimitScope, daily.EffectiveLimit, daily.LastSlot));
        Assert.Contains(new TierKey(RarityType.SS_RARE, TierKind.COSTUME), seven.AllExclusiveTiers);

        BannerSetup eight = table.Find(8)!;
        Assert.Equal(PhasePresets.Regular, eight.Phases);
        // The default slide order: costumes first.
        Assert.Equal([2, 1], eight.Featured.Select(f => f.PromotionOrder));
        Assert.Same(GachaTable.Standard, eight.Profile);
    }

    [Fact]
    public void Parse_RejectsWhatCannotWork()
    {
        static string Banner(string body) => "{\"banners\":[{\"gachaId\":1," + body + "}]}";
        static string Phases(string phases) => Banner("\"phases\":[" + phases + "]");

        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Banner("\"profile\":\"nope\"")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Banner("\"featured\":[{\"type\":\"COSTUME\",\"id\":1,\"share\":1.5}]")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Banner("\"weaponAttribute\":\"FIRE\",\"weaponSkillBehaviour\":\"RECOVERY\"")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Banner("\"guaranteeFeatured\":true,\"featured\":[{\"type\":\"COSTUME\",\"id\":1,\"share\":0.5}]")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Banner("\"rules\":[{\"rarity\":\"SS_RARE\",\"exclusive\":true}]")));
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases("")));                                                                                                 // no phase
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases("{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10},{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10}")));    // a slot twice
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases("{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10,\"limitScope\":\"TOTAL\"}")));            // a limit of nothing
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases("{\"slot\":4,\"kind\":\"MULTI\",\"priceType\":\"CONSUMABLE_ITEM\",\"price\":1,\"draws\":10}")));                    // an item price without the item
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases("{\"slot\":5,\"kind\":\"FIRST_FREE\",\"priceType\":\"GEM\",\"price\":100,\"draws\":10,\"limitScope\":\"ONCE\"}")));  // a free 10x that costs
        Assert.Throws<InvalidDataException>(() => GachaSeed.Parse(Phases(
            "{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":1,\"draws\":10,\"limitScope\":\"TOTAL\",\"limit\":5},{\"slot\":4,\"kind\":\"MULTI\",\"priceType\":\"CONSUMABLE_ITEM\",\"priceId\":1003,\"price\":1,\"draws\":10}")));  // one counter, two limits
        string step = "{\"kind\":\"MULTI\",\"priceType\":\"PAID_GEM\",\"price\":3000,\"draws\":10";
        InvalidDataException stepClash = Assert.Throws<InvalidDataException>(() => GachaSeed.Parse("{\"banners\":[{\"gachaId\":10,\"stepUp\":true,\"phases\":[" + step + ",\"slot\":1}," + step + ",\"slot\":2}," + step + ",\"slot\":3}]},{\"gachaId\":12}]}"));
        Assert.Contains("step-up 10", stepClash.Message);                                                                                                                       // 12 is step 3 of step-up 10

        GachaTable ok = GachaSeed.Parse(Phases("{\"slot\":2,\"kind\":\"MULTI\",\"priceType\":\"GEM\",\"price\":0,\"draws\":10,\"limitScope\":\"PER_DAY\",\"limit\":1}"));
        Assert.Equal(1, ok.Find(1)!.Phases.Single().EffectiveLimit);
    }

    [Fact]
    public void Export_RoundTripsABanner()
    {
        GachaTable table = GachaSeed.Load(GachaSeed.DefaultPath);
        foreach (BannerSetup banner in table.All)
        {
            GachaTable back = GachaSeed.Parse(GachaSeed.Export(banner, table));
            Assert.Equal(GachaSeed.Canonical(banner), GachaSeed.Canonical(back.Find(banner.GachaId)!));
        }

        // The whole seed writes back to the same tables.
        GachaTable rewritten = GachaSeed.Parse(GachaSeed.Serialize(GachaSeed.ToFile(table)));
        Assert.Equal(table.All.Select(GachaSeed.Canonical).Order(), rewritten.All.Select(GachaSeed.Canonical).Order());
    }

    [Fact]
    public void CheckIds_RefusesASummonIdUsedTwice_ByBannersStepsAndBoxSummons()
    {
        PhaseSetup Step(int slot) => new(slot, PhaseKind.MULTI, PriceType.GEM, 0, 3000, 3000, 10);
        BannerSetup stepUp = new() { GachaId = 100, StepUp = true, Phases = [Step(1), Step(2), Step(3)] };
        BannerSetup onAStep = new() { GachaId = 102 };
        BannerSetup onABox = new() { GachaId = 500 };
        BannerSetup stepsOnABox = new() { GachaId = 600, StepUp = true, Phases = [Step(1), Step(2)] };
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
        RateProfile ours = new("boosted", [new RateTier(RarityType.SS_RARE, TierKind.COSTUME, 3), new RateTier(RarityType.RARE, TierKind.WEAPON, 97)], RarityType.SS_RARE);
        RateProfile oursTaken = ours with { Name = "boosted (1)" };
        Dictionary<string, RateProfile> existing = new() { ["standard"] = GachaTable.Standard, ["boosted"] = ours, ["boosted (1)"] = oursTaken with { Tiers = [new RateTier(RarityType.RARE, TierKind.WEAPON, 1)] } };

        static string File(string weight) => "{\"profiles\":{\"boosted\":{\"tiers\":[{\"rarity\":\"SS_RARE\",\"kind\":\"COSTUME\",\"weight\":" + weight + "},{\"rarity\":\"RARE\",\"kind\":\"WEAPON\",\"weight\":97}],\"lastSlot\":\"SS_RARE\"}},"
            + "\"banners\":[{\"gachaId\":7,\"profile\":\"boosted\"},{\"gachaId\":8}]}";

        (List<RateProfile> same, List<BannerSetup> sameBanners) = GachaSeed.MergePresets(existing, GachaSeed.Parse(File("3")), ["boosted"]);
        Assert.Empty(same);
        Assert.Same(ours, sameBanners.Single(b => b.GachaId == 7).Profile);
        Assert.Same(GachaTable.Standard, sameBanners.Single(b => b.GachaId == 8).Profile);

        (List<RateProfile> different, List<BannerSetup> renamedBanners) = GachaSeed.MergePresets(existing, GachaSeed.Parse(File("5")), ["boosted"]);
        RateProfile renamed = Assert.Single(different);
        Assert.Equal("boosted (2)", renamed.Name);
        Assert.Equal(5, renamed.Tiers[0].Weight);
        Assert.Equal("boosted (2)", renamedBanners.Single(b => b.GachaId == 7).Profile.Name);
    }
}
