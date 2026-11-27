using Grpc.Core;
using MariesWonderland.Data;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Omikuji;
using MariesWonderland.Proto.Omikuji;
using MariesWonderland.Tests.Infrastructure;
using Microsoft.Extensions.Time.Testing;
using OmikujiServiceImpl = MariesWonderland.Services.OmikujiService;

namespace MariesWonderland.Tests.Services;

public class OmikujiServiceTests
{
    private const long UserId = 1L;
    private const int NewYear2023 = 3;
    private const int SecondAnniversary = 4;
    private static readonly DateTimeOffset Now = new(2023, 1, 3, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Always rolls the top of the range: the last fortune of an event.</summary>
    private sealed class HighRandom : Random
    {
        public override int Next(int maxValue) => maxValue - 1;
    }

    private static DarkMasterMemoryDatabase Master()
    {
        DarkMasterMemoryDatabase masterDb = new();
        masterDb.EntityMOmikuji.AddRange(
        [
            new EntityMOmikuji { OmikujiId = NewYear2023, StartDatetime = 1672560000000, EndDatetime = 1673164799000, OmikujiAssetId = 300 },
            new EntityMOmikuji { OmikujiId = SecondAnniversary, StartDatetime = 1676707200000, EndDatetime = 1677571199000, OmikujiAssetId = 400 }
        ]);
        return masterDb;
    }

    private static OmikujiTable SeedTable()
    {
        (List<EntitySOmikuji> events, List<EntitySOmikujiFortune> fortunes) = OmikujiStore.ReadSeed(OmikujiStore.DefaultSeedPath);
        return new OmikujiTable(events, fortunes);
    }

    private static (OmikujiServiceImpl Service, DarkUserMemoryDatabase UserDb, FakeTimeProvider Clock) Create()
    {
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        UserDataStore store = new(TimeProvider.System);
        store.ReplaceUser(UserId, userDb);
        FakeTimeProvider clock = new(Now);
        return (new OmikujiServiceImpl(store, Master(), SeedTable(), clock), userDb, clock);
    }

    [Fact]
    public void Draw_GivesAFortuneOfTheEvent_ItsItemsGoToTheGiftBox()
    {
        (OmikujiServiceImpl service, DarkUserMemoryDatabase userDb, _) = Create();

        OmikujiDrawResponse response = service.DrawFortune(UserId, NewYear2023, new HighRandom());

        Assert.Equal(305, response.OmikujiResultAssetId);
        Assert.Equal(5, response.OmikujiItem.Count);
        Assert.Contains(response.OmikujiItem, i => i.PossessionType == (int)PossessionType.CONSUMABLE_ITEM && i.PossessionId == 1 && i.Count == 100_000);
        Assert.Equal(5, userDb.EntitySUserGift.Count);
        Assert.All(userDb.EntitySUserGift, g => Assert.Equal(4, g.DescriptionGiftTextId));
        Assert.Equal(Now.ToUnixTimeMilliseconds(), Assert.Single(userDb.EntityIUserOmikuji).LatestDrawDatetime);
        Assert.Equal(1, Assert.Single(userDb.EntitySUserOmikuji).DrawCount);
    }

    [Fact]
    public void Draw_IsRefused_ASecondTimeTheSameGameDay_AndAllowedAfterTheTurn()
    {
        (OmikujiServiceImpl service, DarkUserMemoryDatabase userDb, FakeTimeProvider clock) = Create();
        service.DrawFortune(UserId, NewYear2023, new HighRandom());

        clock.Advance(TimeSpan.FromHours(19));
        Assert.Throws<RpcException>(() => service.DrawFortune(UserId, NewYear2023, new HighRandom()));

        clock.Advance(TimeSpan.FromHours(1));
        service.DrawFortune(UserId, NewYear2023, new HighRandom());
        Assert.Equal(2, Assert.Single(userDb.EntitySUserOmikuji).DrawCount);
        Assert.Equal(10, userDb.EntitySUserGift.Count);
    }

    [Fact]
    public void Draw_IsRefused_OutsideTheEventsDates_AndForAnUnknownEvent()
    {
        (OmikujiServiceImpl service, DarkUserMemoryDatabase userDb, _) = Create();

        Assert.Throws<RpcException>(() => service.DrawFortune(UserId, SecondAnniversary, new HighRandom()));
        Assert.Throws<RpcException>(() => service.DrawFortune(UserId, 99, new HighRandom()));
        Assert.Empty(userDb.EntityIUserOmikuji);
        Assert.Empty(userDb.EntitySUserGift);
    }

    [Fact]
    public void Draw_GivesMama_OnTheGuaranteedDraw_WhenSheHasntComeUp()
    {
        (OmikujiServiceImpl service, DarkUserMemoryDatabase userDb, _) = Create();
        userDb.EntitySUserOmikuji.Add(new EntitySUserOmikuji { UserId = UserId, OmikujiId = NewYear2023, DrawCount = 6 });

        OmikujiDrawResponse response = service.DrawFortune(UserId, NewYear2023, new HighRandom());

        Assert.Equal(301, response.OmikujiResultAssetId);
        Assert.True(Assert.Single(userDb.EntitySUserOmikuji).HasDrawnMama);
    }

    [Fact]
    public void Draw_RollsAsUsual_OnTheGuaranteedDraw_OnceMamaCameUp()
    {
        (OmikujiServiceImpl service, DarkUserMemoryDatabase userDb, _) = Create();
        userDb.EntitySUserOmikuji.Add(new EntitySUserOmikuji { UserId = UserId, OmikujiId = NewYear2023, DrawCount = 6, HasDrawnMama = true });

        OmikujiDrawResponse response = service.DrawFortune(UserId, NewYear2023, new HighRandom());

        Assert.Equal(305, response.OmikujiResultAssetId);
    }

    [Theory]
    [InlineData(1, 100, 5)]
    [InlineData(2, 200, 17)]
    [InlineData(3, 300, 5)]
    [InlineData(4, 400, 21)]
    [InlineData(5, 500, 21)]
    [InlineData(6, 600, 5)]
    [InlineData(7, 700, 22)]
    public void Seed_HasOneFortunePerResultImage_MamaFirst(int omikujiId, int assetId, int results)
    {
        OmikujiEvent omikujiEvent = SeedTable().Events[omikujiId];

        Assert.Equal(Enumerable.Range(assetId + 1, results), omikujiEvent.Fortunes.Select(f => f.ResultAssetId));
        Assert.True(omikujiEvent.Fortunes[0].IsMama);
        Assert.Single(omikujiEvent.Fortunes, f => f.IsMama);
        Assert.All(omikujiEvent.Fortunes, f => Assert.NotEmpty(f.Rewards));
    }

    [Fact]
    public void Seed_OracleCards_GiveMamaThreePercent_AndEveryCharacterTheSameChance()
    {
        OmikujiEvent cards = SeedTable().Events[7];
        int total = cards.Fortunes.Sum(f => f.Weight);

        Assert.Equal(3 * total, cards.Fortunes[0].Weight * 100);
        Assert.Single(cards.Fortunes.Skip(1).Select(f => f.Weight).Distinct());
        // 10H is the last card of the 3rd anniversary draw: Moldavite.
        Assert.Equal(300018, cards.Fortunes[^1].Rewards[0].PossessionId);
    }
}
