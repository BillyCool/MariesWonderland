using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using MariesWonderland.Configuration;
using MariesWonderland.Data;
using MariesWonderland.Extensions;
using MariesWonderland.Helpers;
using MariesWonderland.Missions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Gacha;
using MariesWonderland.Summons;
using Microsoft.Extensions.Options;

namespace MariesWonderland.Services;

/// <summary>
/// Summons: the banner list, draws (premium, step-up, box), box resets and the ad roulette. Everything about the banners
/// comes from the precomputed <see cref="GachaCatalog"/>; this class only checks, charges, rolls and grants.
/// </summary>
public class GachaService(DarkMasterMemoryDatabase masterDb, UserDataStore store, GameConfig gameConfig, MissionTracker missions, BoxSummonTable boxSummons, GachaCatalogProvider catalogs, TimeProvider timeProvider, IOptions<DevModeOptions> devMode, ILogger<GachaService>? logger = null)
    : MariesWonderland.Proto.Gacha.GachaService.GachaServiceBase
{
    private readonly MissionTracker _missions = missions;
    private readonly BoxSummonTable _boxSummons = boxSummons;
    private readonly DarkMasterMemoryDatabase _masterDb = masterDb;
    private readonly UserDataStore _store = store;
    private readonly GameConfig _gameConfig = gameConfig;
    private readonly GachaCatalogProvider _catalogs = catalogs;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly DevModeOptions _devMode = devMode.Value;

    private const string NaviCommentAssetName = "production";

    /// <summary>
    /// Duplicate costume ranks (prize_1 to prize_5 in ui/gacha_prize/icon): a duplicate draws one at random and its battle
    /// text depends on it, from 20 at rank 1 down to 10 at rank 5 (amounts from the administrator). REVIEW: the odds of each
    /// rank aren't known (equal odds for now).
    /// </summary>
    private static readonly int[] DupBattleTextByRank = [0, 20, 16, 14, 12, 10];
    private const int BattleTextMaterialGroup = 311;

    private GachaCatalog Catalog => _catalogs.GetCatalog(_masterDb, _boxSummons);

    /// <summary>
    /// Returns the filtered and sorted gacha banner catalog, including user gacha state.
    /// </summary>
    public override Task<GetGachaListResponse> GetGachaList(GetGachaListRequest request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);
        GachaCatalog catalog = Catalog;
        long nowMs = NowMs;

        // Banners sort by their listing's sort order, highest first (day one: Vol. 1 at 3450 above Vol. 2 at 3400); the box
        // summons go after them, lowest first.
        List<GachaEntry> entries = [.. catalog.Entries];
        entries.Sort((a, b) =>
        {
            bool aBox = a.BoxSummon != null, bBox = b.BoxSummon != null;
            if (aBox != bBox)
                return aBox ? 1 : -1;
            if (a.SortOrder != b.SortOrder)
                return aBox ? a.SortOrder.CompareTo(b.SortOrder) : b.SortOrder.CompareTo(a.SortOrder);
            return a.GachaId.CompareTo(b.GachaId);
        });

        GetGachaListResponse response = new()
        {
            ConvertedGachaMedal = ConvertExpiredMedals(userDb, catalog.Items, nowMs)
        };

        List<List<Gacha>> groups = [];
        foreach (GachaEntry entry in entries)
        {
            if (request.GachaLabelType.Count > 0 && !request.GachaLabelType.Contains((int)entry.LabelType))
                continue;

            // A premium or step-up banner is listed while its dates run; box summons are always on.
            if (!IsRunning(entry, nowMs))
                continue;

            // A chapter summon is listed once the player has reached its chapter.
            if (entry.BoxSummon is { Kind: BoxSummonKind.CHAPTER } chapterSummon && !BoxSummonTable.IsChapterReached(userDb, _masterDb, chapterSummon))
                continue;

            if (IsHiddenWithoutTickets(entry, userDb, _devMode.IsFreeGachaEnabled))
                continue;

            // The client builds a step-up from one Gacha per step (CalculatorGacha.CreateStepupDataGacha picks the one whose step is the
            // current step and lists the steps from the rest), so the steps of a banner stay together.
            groups.Add(entry.ModeType == GachaModeType.STEPUP
                ? [.. Enumerable.Range(1, entry.MaxStepNumber).Select(step => ToProtoGacha(catalog, entry, userDb, nowMs, step))]
                : [ToProtoGacha(catalog, entry, userDb, nowMs)]);
        }

        // The banners that can be drawn on now come first; those on cooldown (a daily already used, a limit reached) follow them,
        // and the box summons stay last. The sort is stable, so the order within each group is kept.
        static bool IsBoxSummon(List<Gacha> gachaGroup) => gachaGroup[0].GachaModeType == (int)GachaModeType.BOX;
        static bool IsDrawableNow(List<Gacha> gachaGroup) => IsBoxSummon(gachaGroup) || gachaGroup.Any(x => x.GachaPricePhase.Any(p => p.IsEnabled));
        foreach (List<Gacha> group in groups.Where(g => !IsBoxSummon(g) && IsDrawableNow(g)).Concat(groups.Where(g => !IsBoxSummon(g) && !IsDrawableNow(g))).Concat(groups.Where(IsBoxSummon)))
        {
            response.Gacha.AddRange(group);
        }

        return Task.FromResult(response);
    }

    /// <summary>
    /// Returns gacha details for the requested gacha IDs.
    /// </summary>
    public override Task<GetGachaResponse> GetGacha(GetGachaRequest request, ServerCallContext context)
    {
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(context.GetUserId());
        GachaCatalog catalog = Catalog;
        long nowMs = NowMs;
        GetGachaResponse response = new();
        // The client looks the answer up by the id it asked for (PortalCageDailyGacha.GetDataGacha, the daily summon door in
        // Mama's room, is its only caller); a step-up's step id answers with that step.
        foreach (int gachaId in request.GachaId.Distinct())
        {
            if (catalog.FindEntry(gachaId) is { } entry)
            {
                int step = entry.ModeType == GachaModeType.STEPUP ? gachaId - entry.GachaId + 1 : 0;
                response.Gacha[gachaId] = ToProtoGacha(catalog, entry, userDb, nowMs, step);
            }
        }

        return Task.FromResult(response);
    }

    /// <summary>
    /// Executes a gacha draw. Everything is checked before anything changes: the banner runs, the phase is one of its
    /// phases (the current step of a step-up), the limit allows it, the user can pay, and every summon has an item. A
    /// failed check refuses the call with the client's "Process failed." dialog.
    /// </summary>
    public override Task<DrawResponse> Draw(DrawRequest request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);
        long nowMs = NowMs;
        GachaCatalog catalog = Catalog;

        GachaEntry? entry = catalog.FindEntry(request.GachaId);
        PricePhase? phase = entry?.PricePhases.FirstOrDefault(p => p.PhaseId == request.GachaPricePhaseId);
        if (entry == null || phase == null)
        {
            return RefuseDraw(request, "no such banner or price phase");
        }

        int execCount = request.ExecCount > 0 ? request.ExecCount : 1;
        if (entry.BoxSummon is BoxSummon boxSummon)
        {
            return Task.FromResult(DrawBoxSummon(catalog, userDb, entry, boxSummon, phase.DrawCount * execCount, nowMs));
        }

        if (!IsRunning(entry, nowMs))
        {
            return RefuseDraw(request, "the banner isn't running");
        }

        EntitySGachaBannerState? existingState = FindBannerState(userDb, entry.GachaId);
        if (entry.ModeType == GachaModeType.STEPUP && phase.StepNumber != CurrentStep(existingState))
        {
            return RefuseDraw(request, "not the current step");
        }

        if (RoundsUsedUp(entry, existingState))
        {
            return RefuseDraw(request, "every round of the step-up is used");
        }

        if (entry.ModeType == GachaModeType.BASIC && phase.Limit > 0 && UsedExecs(userDb, entry.GachaId, phase, nowMs) + execCount > phase.Limit)
        {
            return RefuseDraw(request, "the phase's limit is reached");
        }

        // A ticket pays the number of summons it names: the single ticket one summon, the 10x ticket ten. It is never used up to
        // stand in for more (ten single tickets can't pay a 10x), and tickets are never mixed with gems.
        if (phase.PriceType == PriceType.CONSUMABLE_ITEM && execCount > phase.DrawCount)
        {
            return RefuseDraw(request, "a ticket pays at most as many summons as its phase draws");
        }

        // The client only repeats a ticket phase (the confirm dialog's 1 / 5 / 10 selector); a gem or free button always sends
        // one. A step-up must never take more: it moves on one step per draw, so a free step would hand out summons for nothing.
        if (phase.PriceType != PriceType.CONSUMABLE_ITEM && execCount != 1)
        {
            return RefuseDraw(request, "only a ticket phase can be repeated in one draw");
        }

        // A step-up moves on one step per draw, so not even a ticket step can be taken more than once at a time.
        if (entry.ModeType == GachaModeType.STEPUP && execCount != 1)
        {
            return RefuseDraw(request, "a step-up step is drawn once at a time");
        }

        int totalCost = PriceOf(entry, phase) * execCount;
        if (!CanPay(userDb, phase.PriceType, phase.PriceId, totalCost))
        {
            return RefuseDraw(request, "the user can't pay");
        }

        int drawCount = phase.DrawCount * execCount;
        HashSet<int>? unowned = catalog.SetupOf(entry.GachaId).UnownedCostumes ? [.. userDb.EntityIUserCostume.Select(c => c.CostumeId)] : null;
        List<PoolItem>? drawnItems = DrawPremium(catalog, entry, phase, drawCount, unowned);
        if (drawnItems == null)
        {
            return RefuseDraw(request, "a summon landed on a tier with no item");
        }

        // Everything checked: charge, count, grant.
        if (totalCost > 0)
        {
            DeductPrice(userDb, phase.PriceType, phase.PriceId, totalCost);
        }

        EntitySGachaBannerState bannerState = existingState ?? GetOrCreateBannerState(userDb, entry.GachaId);
        if (entry.ModeType == GachaModeType.STEPUP)
        {
            bannerState.StepNumber = CurrentStep(bannerState) + 1;
            if (bannerState.StepNumber > entry.MaxStepNumber)
            {
                bannerState.StepNumber = 1;
                bannerState.LoopCount++;
            }
        }

        // One shard per summon (the shard items the user holds are the only count; the possession cap applies).
        int medalBonus = entry.Medal != null && entry.Medal.GachaMedalId != 0 ? drawCount : 0;

        bannerState.DrawCount += drawCount;
        if (phase.Kind is { } kind && entry.ModeType == GachaModeType.BASIC)
        {
            CountExecs(userDb, entry.GachaId, kind, phase.LimitScope, execCount, nowMs);
        }

        // "Owned" for duplicates: the costumes held. "New" for weapons: never obtained before (the weapon notes keep every
        // weapon ever owned, even after it was used up).
        HashSet<int> ownedCostumeIds = [.. userDb.EntityIUserCostume.Select(c => c.CostumeId)];
        HashSet<int> ownedWeaponIds = [.. userDb.EntityIUserWeaponNote.Select(n => n.WeaponId), .. userDb.EntityIUserWeapon.Select(w => w.WeaponId)];
        CostumeWeaponPairs.Snapshot pairs = catalog.Pairs;

        // "Max Awakening" banners: every costume comes with the materials for its awakenings, to the gift box.
        int awakeningGrant = catalog.SetupOf(entry.GachaId).AwakeningGrant;
        IReadOnlyList<int>? rankWeights = catalog.SetupOf(entry.GachaId).DuplicateRankWeights;
        Dictionary<int, int> awakeningMaterials = [];

        List<DrawGachaOddsItem> gachaResults = new(drawCount);
        foreach (PoolItem item in drawnItems)
        {
            if (item.PossessionType == (int)PossessionType.COSTUME)
            {
                gachaResults.Add(GrantCostume(userDb, item.PossessionId, pairs.WeaponOf(item.PossessionId), ownedCostumeIds, ownedWeaponIds, nowMs, rankWeights));
                if (awakeningGrant > 0)
                {
                    foreach ((int materialId, int count) in AwakeningMaterials(item.PossessionId, awakeningGrant))
                    {
                        awakeningMaterials[materialId] = awakeningMaterials.GetValueOrDefault(materialId) + count;
                    }
                }
            }
            else
            {
                bool isNew = !ownedWeaponIds.Contains(item.PossessionId);
                WeaponHelper.GrantWeapon(userDb, item.PossessionId, _masterDb, nowMs);
                ownedWeaponIds.Add(item.PossessionId);
                gachaResults.Add(new DrawGachaOddsItem
                {
                    GachaItem = new GachaItem { PossessionType = item.PossessionType, PossessionId = item.PossessionId, Count = 1, IsNew = isNew },
                    GachaItemBonus = new GachaItem()
                });
            }

            // The client builds a result item from MedalBonus without a null check (CalculatorGacha.CreateDataPossessionItem): a result
            // with the field unset ends the draw flow in a silent null reference, so a banner without a shard sends an empty one.
            gachaResults[^1].MedalBonus = medalBonus > 0 && entry.Medal != null
                ? new GachaBonus { PossessionType = (int)PossessionType.CONSUMABLE_ITEM, PossessionId = entry.Medal.ConsumableItemId, Count = 0 }
                : new GachaBonus();
        }

        // Grant medal consumable items (1 per draw)
        if (entry.Medal != null && medalBonus > 0)
        {
            PossessionHelper.GrantPossession(userDb, PossessionType.CONSUMABLE_ITEM, entry.Medal.ConsumableItemId, medalBonus, _masterDb, nowMs);
        }

        DrawResponse response = new()
        {
            NextGacha = ToProtoGacha(catalog, entry, userDb, nowMs)
        };
        response.GachaResult.AddRange(gachaResults);

        // The phase's bonus items come with every execution, to the gift box.
        foreach (BannerBonus bonus in phase.Bonus)
        {
            int bonusCount = bonus.Count * execCount;
            GiftBoxHelper.AddGift(userDb, bonus.PossessionType, bonus.PossessionId, bonusCount, nowMs);
            response.GachaBonus.Add(new GachaBonus { PossessionType = (int)bonus.PossessionType, PossessionId = bonus.PossessionId, Count = bonusCount });
        }

        foreach ((int materialId, int count) in awakeningMaterials.OrderBy(m => m.Key))
        {
            GiftBoxHelper.AddGift(userDb, PossessionType.MATERIAL, materialId, count, nowMs);
            response.GachaBonus.Add(new GachaBonus { PossessionType = (int)PossessionType.MATERIAL, PossessionId = materialId, Count = count });
        }

        // Missions name a banner by its id (a step-up's is its first step's).
        int[] gachaIds = [entry.GachaId];
        int priceItemId = phase.PriceType == PriceType.CONSUMABLE_ITEM ? phase.PriceId : 0;
        _missions.RecordGachaDraw(userDb, entry.LabelType, gachaIds, isDailyFreeDraw: false, response.GachaResult.Count, nowMs, priceItemId);

        return Task.FromResult(response);
    }

    /// <summary>
    /// The materials the first <paramref name="steps"/> awakenings of a costume use (m_costume_awaken: each step takes the
    /// material group of the highest step limit at or below it), added up.
    /// </summary>
    private List<(int MaterialId, int Count)> AwakeningMaterials(int costumeId, int steps)
    {
        EntityMCostumeAwaken? awaken = _masterDb.EntityMCostumeAwaken.FirstOrDefault(a => a.CostumeId == costumeId);
        if (awaken == null)
        {
            return [];
        }

        List<EntityMCostumeAwakenStepMaterialGroup> groups = [.. _masterDb.EntityMCostumeAwakenStepMaterialGroup.Where(g => g.CostumeAwakenStepMaterialGroupId == awaken.CostumeAwakenStepMaterialGroupId)];
        Dictionary<int, int> total = [];
        for (int step = 1; step <= steps; step++)
        {
            EntityMCostumeAwakenStepMaterialGroup? group = groups.Where(g => g.AwakenStepLowerLimit <= step).OrderByDescending(g => g.AwakenStepLowerLimit).FirstOrDefault();
            if (group == null)
            {
                continue;
            }

            foreach (EntityMCostumeAwakenMaterialGroup material in _masterDb.EntityMCostumeAwakenMaterialGroup.Where(m => m.CostumeAwakenMaterialGroupId == group.CostumeAwakenMaterialGroupId))
            {
                total[material.MaterialId] = total.GetValueOrDefault(material.MaterialId) + material.Count;
            }
        }

        return [.. total.Select(t => (t.Key, t.Value))];
    }

    /// <summary>A drawn costume: new, it is granted with its weapon; a duplicate turns into its exchange items (gift box) and still brings its weapon.</summary>
    private DrawGachaOddsItem GrantCostume(DarkUserMemoryDatabase userDb, int costumeId, int weaponId, HashSet<int> ownedCostumes, HashSet<int> ownedWeapons, long nowMs, IReadOnlyList<int>? rankWeights = null)
    {
        bool isNew = !ownedCostumes.Contains(costumeId);

        // The paired weapon always comes with the costume (weapons stack); the client's result screen needs it next to the
        // costume, and without it the result screen hangs.
        GachaItem weaponItem = new();
        if (weaponId > 0)
        {
            WeaponHelper.GrantWeapon(userDb, weaponId, _masterDb, nowMs);
            weaponItem = new GachaItem { PossessionType = (int)PossessionType.WEAPON, PossessionId = weaponId, Count = 1, IsNew = !ownedWeapons.Contains(weaponId) };
            ownedWeapons.Add(weaponId);
        }

        DrawGachaOddsItem result = new()
        {
            GachaItem = new GachaItem { PossessionType = (int)PossessionType.COSTUME, PossessionId = costumeId, Count = 1, IsNew = isNew },
            GachaItemBonus = weaponItem
        };

        if (isNew)
        {
            PossessionHelper.GrantCostume(userDb, costumeId, _masterDb, nowMs);
            ownedCostumes.Add(costumeId);
            return result;
        }

        // Costume duplicate: it turns into the costume's exchange items (m_costume_duplication_exchange_possession_group), sent to the gift box.
        int dupGrade = RollDuplicateRank(rankWeights);
        result.DuplicationBonusGrade = dupGrade;
        foreach (EntityMCostumeDuplicationExchangePossessionGroup exchange in _masterDb.EntityMCostumeDuplicationExchangePossessionGroup.Where(e => e.CostumeId == costumeId))
        {
            int exchangeCount = exchange.PossessionId / 1000 == BattleTextMaterialGroup ? DupBattleTextByRank[dupGrade] : exchange.Count;
            GiftBoxHelper.AddGift(userDb, exchange.PossessionType, exchange.PossessionId, exchangeCount, nowMs);
            result.DuplicationBonus.Add(new GachaBonus { PossessionType = (int)exchange.PossessionType, PossessionId = exchange.PossessionId, Count = exchangeCount });
        }

        return result;
    }

    /// <summary>A duplicate's rank 1 to 5: equal odds, or the banner's weights for rank 1 to 5.</summary>
    private static int RollDuplicateRank(IReadOnlyList<int>? weights)
    {
        if (weights == null || weights.Count != DupBattleTextByRank.Length - 1)
        {
            return Random.Shared.Next(1, DupBattleTextByRank.Length);
        }

        int roll = Random.Shared.Next(weights.Sum());
        for (int rank = 1; rank < DupBattleTextByRank.Length; rank++)
        {
            roll -= weights[rank - 1];
            if (roll < 0)
            {
                return rank;
            }
        }

        return DupBattleTextByRank.Length - 1;
    }

    /// <summary>
    /// Puts the phase the user will draw with first for each number of summons (a ticket they hold, else the first phase still
    /// enabled, so a used first-free summon gives way to the paid one), in the order the counts first appear, and the other
    /// phases after them: the client shows the first two phases as its buttons.
    /// </summary>
    private static void PreferUsablePhases(Google.Protobuf.Collections.RepeatedField<GachaPricePhase> phases, DarkUserMemoryDatabase userDb)
    {
        List<GachaPricePhase> list = [.. phases];
        List<GachaPricePhase> chosen = [];
        foreach (IGrouping<int, GachaPricePhase> group in list.GroupBy(p => p.DrawCount))
        {
            chosen.Add(group.FirstOrDefault(p => p.PriceType == (int)PriceType.CONSUMABLE_ITEM && p.IsEnabled && CanPay(userDb, PriceType.CONSUMABLE_ITEM, p.PriceId, p.Price))
                ?? group.FirstOrDefault(p => p.IsEnabled && p.PriceType != (int)PriceType.CONSUMABLE_ITEM)
                ?? group.First());
        }

        phases.Clear();
        phases.AddRange(chosen);
        phases.AddRange(list.Where(p => !chosen.Contains(p)));
    }

    /// <summary>Fails the call so the client shows its own error dialog; an empty success played the door animation and ended on a blank result screen.</summary>
    private Task<DrawResponse> RefuseDraw(DrawRequest request, string reason)
    {
        logger?.LogWarning("Draw refused (gacha {GachaId}, phase {PhaseId}, x{ExecCount}): {Reason}", request.GachaId, request.GachaPricePhaseId, request.ExecCount, reason);
        throw GameError.Refuse(reason, transition: ScreenTransition.FunctionTop);
    }

    /// <summary>
    /// Resets a box gacha banner: clears drew counts and increments the box number.
    /// </summary>
    public override Task<ResetBoxGachaResponse> ResetBoxGacha(ResetBoxGachaRequest request, ServerCallContext context)
    {
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(context.GetUserId());
        GachaCatalog catalog = Catalog;
        GachaEntry? entry = catalog.FindEntry(request.GachaId);
        if (entry == null)
        {
            return Task.FromResult(new ResetBoxGachaResponse());
        }

        // Box summons refill on their own schedule (chapter summons monthly), never on request, and no other banner has a box:
        // nothing changes, the answer is the banner as it is.
        return Task.FromResult(new ResetBoxGachaResponse
        {
            Gacha = ToProtoGacha(catalog, entry, userDb, NowMs)
        });
    }

    /// <summary>
    /// Returns the current daily reward gacha availability and draw count.
    /// </summary>
    public override Task<GetRewardGachaResponse> GetRewardGacha(Empty request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);

        int maxCount = _gameConfig.RewardGachaDailyMaxCount > 0 ? _gameConfig.RewardGachaDailyMaxCount : 5;
        long todayStart = GameDayHelper.StartOfDay(NowMs);

        EntitySGachaRewardState? rewardState = userDb.EntitySGachaRewardState.FirstOrDefault(rs => rs.UserId == userId);
        int drawCount = rewardState?.TodaysCurrentDrawCount ?? 0;
        if (rewardState == null || rewardState.LastRewardDrawDate < todayStart)
        {
            drawCount = 0;
        }

        return Task.FromResult(new GetRewardGachaResponse
        {
            Available = drawCount < maxCount,
            TodaysCurrentDrawCount = drawCount,
            DailyMaxCount = maxCount
        });
    }

    /// <summary>
    /// Spins the daily ad roulette: grants 10, 30, 50, 100 or 3000 free gems and counts the spin for today.
    /// </summary>
    public override Task<RewardDrawResponse> RewardDraw(RewardDrawRequest request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);
        long nowMs = NowMs;
        long todayStart = GameDayHelper.StartOfDay(nowMs);

        int maxCount = _gameConfig.RewardGachaDailyMaxCount > 0 ? _gameConfig.RewardGachaDailyMaxCount : 5;

        EntitySGachaRewardState? rewardState = userDb.EntitySGachaRewardState.FirstOrDefault(rs => rs.UserId == userId);
        if (rewardState == null)
        {
            rewardState = new EntitySGachaRewardState
            {
                UserId = userId
            };
            userDb.EntitySGachaRewardState.Add(rewardState);
        }

        int currentCount = rewardState.TodaysCurrentDrawCount;
        if (rewardState.LastRewardDrawDate < todayStart)
        {
            currentCount = 0;
        }

        if (maxCount - currentCount <= 0)
        {
            return Task.FromResult(new RewardDrawResponse());
        }

        int gems = RollRouletteGems(Random.Shared.Next(RouletteTotalWeight));
        if (userDb.EntityIUserGem.Count == 0)
        {
            userDb.EntityIUserGem.Add(new EntityIUserGem { UserId = userId });
        }

        PossessionHelper.GrantPossession(userDb, PossessionType.FREE_GEM, 0, gems, _masterDb, nowMs);

        int newCount = currentCount + 1;
        rewardState.TodaysCurrentDrawCount = newCount;
        rewardState.DailyMaxCount = maxCount;
        rewardState.LastRewardDrawDate = nowMs;
        rewardState.RewardAvailable = newCount < maxCount;

        // The client picks the roulette animation from this count, so it must be one of the RouletteRewards amounts.
        RewardDrawResponse response = new();
        response.RewardGachaResult.Add(new RewardGachaItem
        {
            PossessionType = (int)PossessionType.FREE_GEM,
            PossessionId = 0,
            Count = gems
        });

        // A free daily pull counts as a draw for gacha missions (user-confirmed).
        _missions.RecordGachaDraw(userDb, labelType: null, [], isDailyFreeDraw: true, 1, nowMs);

        return Task.FromResult(response);
    }

    /// <summary>
    /// Free gems per roulette spin and their weights (user-set odds, out of 1000): 10 at 50%, 30 at 25%, 50 at 15%,
    /// 100 at 9.5% and 3000 at 0.5%. The client only has roulette animations for these five amounts.
    /// </summary>
    private static readonly (int Gems, int Weight)[] RouletteRewards = [(10, 500), (30, 250), (50, 150), (100, 95), (3000, 5)];

    private static readonly int RouletteTotalWeight = RouletteRewards.Sum(r => r.Weight);

    /// <summary>Maps a roll in [0, total weight) to a roulette gem amount.</summary>
    public static int RollRouletteGems(int roll)
    {
        foreach ((int gems, int weight) in RouletteRewards)
        {
            if (roll < weight)
            {
                return gems;
            }

            roll -= weight;
        }

        return RouletteRewards[^1].Gems;
    }

    #region Dates, prices and limits

    private long NowMs => _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>
    /// Whether a banner can be listed and drawn now: box summons always, a premium or step-up banner between its master
    /// data dates, or always with <see cref="DevModeOptions.IsAllBannersEnabled"/>.
    /// </summary>
    private bool IsRunning(GachaEntry entry, long nowMs)
        => entry.BoxSummon != null || _devMode.IsAllBannersEnabled || (entry.StartDatetime <= nowMs && nowMs < entry.EndDatetime);

    /// <summary>The dates the client is shown: the master data's, or a window around now for box summons and in all-banners mode.</summary>
    private (long Start, long End) ShownWindow(GachaEntry entry, long nowMs)
        => entry.BoxSummon != null || _devMode.IsAllBannersEnabled
            ? (nowMs - TimeSpan.FromDays(3).Ticks / TimeSpan.TicksPerMillisecond, nowMs + TimeSpan.FromDays(3).Ticks / TimeSpan.TicksPerMillisecond)
            : (entry.StartDatetime, entry.EndDatetime);

    /// <summary>The price charged: <see cref="DevModeOptions.IsFreeGachaEnabled"/> makes every premium and step-up phase free (box tickets keep their price: with 0 the client offers "0 summons").</summary>
    private int PriceOf(GachaEntry entry, PricePhase phase) => _devMode.IsFreeGachaEnabled && entry.BoxSummon == null ? 0 : phase.Price;

    private int RegularPriceOf(GachaEntry entry, PricePhase phase) => _devMode.IsFreeGachaEnabled && entry.BoxSummon == null ? 0 : phase.RegularPrice;

    private static int CurrentStep(EntitySGachaBannerState? state) => state?.StepNumber > 0 ? state.StepNumber : 1;

    /// <summary>A step-up with a round limit is finished once the player has gone through all the steps that many times.</summary>
    private static bool RoundsUsedUp(GachaEntry entry, EntitySGachaBannerState? state)
        => entry.ModeType == GachaModeType.STEPUP && entry.MaxRounds > 0 && (state?.LoopCount ?? 0) >= entry.MaxRounds;

    /// <summary>How many times the user ran the banner's phases of this phase's kind (today's count for a daily limit).</summary>
    private static int UsedExecs(DarkUserMemoryDatabase userDb, int gachaId, PricePhase phase, long nowMs)
    {
        if (phase.Kind is not { } kind)
        {
            return 0;
        }

        EntitySGachaPhaseState? state = userDb.EntitySGachaPhaseState.FirstOrDefault(s => s.GachaId == gachaId && s.Kind == (int)kind);
        if (state == null)
        {
            return 0;
        }

        return phase.LimitScope == LimitScope.PER_DAY && state.WindowStart != GameDayHelper.StartOfDay(nowMs) ? 0 : state.Count;
    }

    private static void CountExecs(DarkUserMemoryDatabase userDb, int gachaId, PhaseKind kind, LimitScope scope, int execCount, long nowMs)
    {
        EntitySGachaPhaseState? state = userDb.EntitySGachaPhaseState.FirstOrDefault(s => s.GachaId == gachaId && s.Kind == (int)kind);
        if (state == null)
        {
            state = new EntitySGachaPhaseState { UserId = userDb.UserId, GachaId = gachaId, Kind = (int)kind };
            userDb.EntitySGachaPhaseState.Add(state);
        }

        if (scope == LimitScope.PER_DAY)
        {
            long today = GameDayHelper.StartOfDay(nowMs);
            if (state.WindowStart != today)
            {
                state.WindowStart = today;
                state.Count = 0;
            }
        }

        state.Count += execCount;
    }

    /// <summary>
    /// A banner paid with tickets alone is hidden while the user holds none of its tickets (the game's own behaviour), unless
    /// summons are free. The summon list and Mama's banner both apply it.
    /// </summary>
    public static bool IsHiddenWithoutTickets(GachaEntry entry, DarkUserMemoryDatabase userDb, bool isFreeGacha)
        => !isFreeGacha && entry.BoxSummon == null && entry.PricePhases.Count > 0 && entry.PricePhases.All(p => p.PriceType == PriceType.CONSUMABLE_ITEM)
            && !entry.PricePhases.Any(p => CanPay(userDb, p.PriceType, p.PriceId, p.Price));

    /// <summary>Whether the user holds the price: the item, paid gems, or gems (free first, then paid).</summary>
    private static bool CanPay(DarkUserMemoryDatabase userDb, PriceType priceType, int priceId, int amount)
    {
        if (amount <= 0)
        {
            return true;
        }

        EntityIUserGem? gem = userDb.EntityIUserGem.FirstOrDefault();
        return priceType switch
        {
            PriceType.CONSUMABLE_ITEM => (userDb.EntityIUserConsumableItem.FirstOrDefault(c => c.ConsumableItemId == priceId)?.Count ?? 0) >= amount,
            PriceType.GEM => gem != null && (long)gem.FreeGem + gem.PaidGem >= amount,
            PriceType.PAID_GEM => gem != null && gem.PaidGem >= amount,
            _ => false
        };
    }

    /// <summary>Takes the price; <see cref="CanPay"/> has been checked.</summary>
    private static void DeductPrice(DarkUserMemoryDatabase userDb, PriceType priceType, int priceId, int amount)
    {
        switch (priceType)
        {
            case PriceType.CONSUMABLE_ITEM:
                userDb.EntityIUserConsumableItem.First(c => c.ConsumableItemId == priceId).Count -= amount;
                break;
            case PriceType.GEM:
                {
                    EntityIUserGem gem = userDb.EntityIUserGem.First();
                    int fromFree = Math.Min(gem.FreeGem, amount);
                    gem.FreeGem -= fromFree;
                    gem.PaidGem -= amount - fromFree;
                    break;
                }
            case PriceType.PAID_GEM:
                userDb.EntityIUserGem.First().PaidGem -= amount;
                break;
        }
    }

    #endregion

    #region Medals

    /// <summary>The Bookmark (consumable 24, "an item used at the Bookmark Exchange"): what unspent shards turn into.</summary>
    public const int BookmarkConsumableItemId = 24;

    /// <summary>
    /// Converts the shards nothing can be spent on any more: once a shard's own <c>AutoConvertDatetime</c> in the master
    /// data has passed (<see cref="SummonItems.ShardAutoConvert"/>), the shards the user still holds are taken away and
    /// the same number of Bookmarks (times the shard's conversion rate, 1 for all) are given. The client shows the result
    /// as a popup on the summon screen. The shard items held are the only count, so a second call finds nothing to convert.
    /// </summary>
    private ConvertedGachaMedal ConvertExpiredMedals(DarkUserMemoryDatabase userDb, SummonItems items, long nowMs)
    {
        ConvertedGachaMedal converted = new()
        {
            ObtainPossession = new ConsumableItemPossession { ConsumableItemId = BookmarkConsumableItemId }
        };

        // Every shard in the master data, listed banner or not.
        foreach (IGrouping<int, EntityMGachaMedal> shard in _masterDb.EntityMGachaMedal.GroupBy(m => m.ConsumableItemId))
        {
            if (!items.ShardAutoConvert.TryGetValue(shard.Key, out long convertsAt) || convertsAt <= 0 || nowMs < convertsAt)
                continue;

            EntityIUserConsumableItem? held = userDb.EntityIUserConsumableItem.FirstOrDefault(c => c.ConsumableItemId == shard.Key);
            if (held == null || held.Count <= 0)
                continue;

            int rate = Math.Max(1, shard.Max(m => m.ConversionRate));
            int bookmarks = held.Count * rate;
            converted.ConvertedMedalPossession.Add(new ConsumableItemPossession { ConsumableItemId = shard.Key, Count = held.Count });
            held.Count = 0;
            PossessionHelper.GrantPossession(userDb, PossessionType.CONSUMABLE_ITEM, BookmarkConsumableItemId, bookmarks, _masterDb, nowMs);
            converted.ObtainPossession.Count += bookmarks;
        }

        return converted;
    }

    #endregion

    #region Box Summons

    /// <summary>
    /// Draws from a box summon: one ticket per draw (capped at the tickets owned), one prize per ticket. A chapter
    /// summon's featured prizes are per player and refill on the 1st of each month; Mama's Dream limited prizes are
    /// shared by every player on the server. Gems go to the gift box, everything else straight to the inventory.
    /// </summary>
    private DrawResponse DrawBoxSummon(GachaCatalog catalog, DarkUserMemoryDatabase userDb, GachaEntry entry, BoxSummon summon, int requestedDraws, long nowMs)
    {
        int tickets = userDb.EntityIUserConsumableItem.FirstOrDefault(c => c.ConsumableItemId == summon.TicketItemId)?.Count ?? 0;
        int draws = _devMode.IsFreeGachaEnabled ? requestedDraws : Math.Min(requestedDraws, tickets);
        EntitySGachaBannerState bannerState = GetOrCreateBannerState(userDb, entry.GachaId);
        if (summon.Kind == BoxSummonKind.CHAPTER && IsBoxRefillDue(bannerState, nowMs))
        {
            bannerState.BoxDrewCounts = [];
            bannerState.BoxRefillDatetime = nowMs;
        }

        if (draws > 0 && !_devMode.IsFreeGachaEnabled)
        {
            DeductPrice(userDb, PriceType.CONSUMABLE_ITEM, summon.TicketItemId, draws);
        }

        DrawResponse response = new();
        for (int i = 0; i < draws; i++)
        {
            BoxSummonPrize prize = PickBoxSummonPrize(summon, bannerState);
            bool isNew = !IsOwned(userDb, prize.PossessionType, prize.PossessionId);
            GrantBoxSummonPrize(userDb, prize, nowMs);
            response.GachaResult.Add(new DrawGachaOddsItem
            {
                GachaItem = new GachaItem
                {
                    PossessionType = (int)prize.PossessionType,
                    PossessionId = prize.PossessionId,
                    Count = prize.Count,
                    IsNew = isNew
                },
                GachaItemBonus = new GachaItem()
            });
        }

        bannerState.DrawCount += draws;
        response.NextGacha = ToProtoGacha(catalog, entry, userDb, nowMs);
        if (draws > 0)
        {
            _missions.RecordGachaDraw(userDb, entry.LabelType, [entry.GachaId], isDailyFreeDraw: false, draws, nowMs, summon.TicketItemId);
        }

        return response;
    }

    /// <summary>
    /// Picks one prize by weight among the unlimited prizes and the limited (featured) ones still in stock. A limited
    /// prize won is claimed at once (per player for chapter summons, server-wide for Mama's Dream).
    /// </summary>
    private BoxSummonPrize PickBoxSummonPrize(BoxSummon summon, EntitySGachaBannerState bannerState)
    {
        BoxSummonPool pool = summon.Pool;
        bool isShared = summon.Kind == BoxSummonKind.MAMAS_DREAM;
        long unlimitedTotal = pool.Unlimited.Sum(p => (long)p.Weight);
        List<long> limitedWeights = [.. pool.Limited.Select((prize, index) =>
        {
            int claimed = isShared ? _store.SharedPrizeClaimed(summon.GachaId, index) : bannerState.BoxDrewCounts.GetValueOrDefault(index);
            return claimed < prize.Stock ? (long)prize.Weight : 0;
        })];
        long roll = Random.Shared.NextInt64(limitedWeights.Sum() + unlimitedTotal);

        for (int index = 0; index < limitedWeights.Count; index++)
        {
            if (roll >= limitedWeights[index])
            {
                roll -= limitedWeights[index];
                continue;
            }

            if (!isShared)
            {
                bannerState.BoxDrewCounts[index] = bannerState.BoxDrewCounts.GetValueOrDefault(index) + 1;
                return pool.Limited[index];
            }

            // Another player may have taken the last one meanwhile; then it's an unlimited prize.
            return _store.TryClaimSharedPrize(summon.GachaId, index, pool.Limited[index].Stock)
                ? pool.Limited[index]
                : PickUnlimitedPrize(pool, Random.Shared.NextInt64(unlimitedTotal));
        }

        return PickUnlimitedPrize(pool, roll);
    }

    private static BoxSummonPrize PickUnlimitedPrize(BoxSummonPool pool, long roll)
    {
        foreach (BoxSummonPrize prize in pool.Unlimited)
        {
            if (roll < prize.Weight)
            {
                return prize;
            }

            roll -= prize.Weight;
        }

        return pool.Unlimited[^1];
    }

    /// <summary>Gems are sent to the gift box; every other prize is added to the inventory directly.</summary>
    private void GrantBoxSummonPrize(DarkUserMemoryDatabase userDb, BoxSummonPrize prize, long nowMs)
    {
        if (prize.PossessionType is PossessionType.FREE_GEM or PossessionType.PAID_GEM)
        {
            GiftBoxHelper.AddGift(userDb, prize.PossessionType, prize.PossessionId, prize.Count, nowMs);
            return;
        }

        PossessionHelper.GrantPossession(userDb, prize.PossessionType, prize.PossessionId, prize.Count, _masterDb, nowMs);
    }

    private static bool IsOwned(DarkUserMemoryDatabase userDb, PossessionType type, int id) => type switch
    {
        PossessionType.MATERIAL => userDb.EntityIUserMaterial.Any(m => m.MaterialId == id && m.Count > 0),
        PossessionType.CONSUMABLE_ITEM => userDb.EntityIUserConsumableItem.Any(c => c.ConsumableItemId == id && c.Count > 0),
        _ => false
    };

    #endregion

    #region Proto Conversion

    /// <summary>Whether a chapter box summon's monthly refill hasn't happened yet this month.</summary>
    private static bool IsBoxRefillDue(EntitySGachaBannerState bannerState, long nowMs)
        => bannerState.BoxRefillDatetime < GameDayHelper.StartOfMonth(nowMs);

    /// <summary>
    /// What the client's box screen lists: the box's featured (limited) prizes as targets with how many can be won
    /// and how many were (per player for chapter summons, server-wide for Mama's Dream).
    /// </summary>
    private List<GachaOddsItem> BuildBoxPromotionItems(BoxSummon box, EntitySGachaBannerState? bannerState, long nowMs)
    {
        bool isShared = box.Kind == BoxSummonKind.MAMAS_DREAM;
        // The monthly refill shows before the month's first draw applies it.
        bool isRefillDue = box.Kind == BoxSummonKind.CHAPTER && bannerState != null && IsBoxRefillDue(bannerState, nowMs);
        return [.. box.Pool.Limited.Select((prize, index) => new GachaOddsItem
        {
            GachaItem = new GachaItem
            {
                PossessionType = (int)prize.PossessionType,
                PossessionId = prize.PossessionId,
                Count = prize.Count,
                PromotionOrder = index + 1
            },
            GachaItemBonus = new GachaItem(),
            MaxDrawableCount = prize.Stock,
            DrewCount = isShared ? _store.SharedPrizeClaimed(box.GachaId, index) : isRefillDue ? 0 : bannerState?.BoxDrewCounts.GetValueOrDefault(index) ?? 0,
            IsTarget = true
        })];
    }

    /// <summary>
    /// The slides the summon screen shows next to the banner art, one per promoted featured item: a costume slide carries
    /// its weapon as the pair (the client's Weapon button), and a featured weapon gets a slide of its own. The client keeps
    /// an item only when its promotion order is set, and it builds the Weapon button by finding the pair in the list the
    /// other way round, so the pair carries the same order as its costume.
    /// </summary>
    private static List<GachaOddsItem> BuildFeaturedPromotionItems(GachaCatalog catalog, GachaEntry entry)
        => [.. catalog.SlidesFor(entry.GachaId).Take(GachaCatalog.MaxSlides).Select((slide, index) => new GachaOddsItem
        {
            GachaItem = new GachaItem { PossessionType = (int)slide.PossessionType, PossessionId = slide.PossessionId, Count = 1, PromotionOrder = index + 1 },
            GachaItemBonus = slide.PairedWeaponId > 0
                ? new GachaItem { PossessionType = (int)PossessionType.WEAPON, PossessionId = slide.PairedWeaponId, Count = 1, PromotionOrder = index + 1 }
                : new GachaItem(),
            IsTarget = true
        })];

    /// <summary>
    /// The badge the client puts on a phase's button, from its price and limit (CalculatorGacha.CreateGachaBadgeLabelText):
    /// 1 none, 2 the executions left ("Free" in front when the phase costs nothing), 3 "Paid Only", 4 "Paid Only" with the
    /// executions left, 5 a step-up's step, 6 its step with "Paid Only". Box summons show none.
    /// </summary>
    private static int BadgeTypeOf(GachaEntry entry, PricePhase phase, bool stepUp)
    {
        bool paid = phase.PriceType == PriceType.PAID_GEM;
        if (stepUp)
        {
            return paid ? 6 : 5;
        }

        if (entry.ModeType != GachaModeType.BASIC)
        {
            return 1;
        }

        return phase.Limit > 0 ? (paid ? 4 : 2) : paid ? 3 : 1;
    }

    /// <summary>
    /// Converts a GachaEntry to the protobuf Gacha message with its price phases, mode and the user's banner state.
    /// </summary>
    private Gacha ToProtoGacha(GachaCatalog catalog, GachaEntry entry, DarkUserMemoryDatabase userDb, long nowMs, int step = 0)
    {
        EntitySGachaBannerState? bannerState = FindBannerState(userDb, entry.GachaId);

        // A step-up is sent as one Gacha per step: its own gacha id (the first step's plus the step), only its own phase, and the
        // user's current step. With no step given it is the current step's.
        bool stepUp = entry.ModeType == GachaModeType.STEPUP;
        if (stepUp && step == 0)
        {
            step = CurrentStep(bannerState);
        }
        (long start, long end) = ShownWindow(entry, nowMs);
        bool isChapter = entry.BoxSummon?.Kind == BoxSummonKind.CHAPTER;

        // A banner with a daily limit resets daily: the client then shows its once-a-day phase as the "Once per day" button
        // (GachaTopScreenPresenter.SetupGachaButtons: auto reset type DAILY and a first phase with exactly 1 execution allowed).
        bool isDaily = entry.ModeType == GachaModeType.BASIC && entry.PricePhases.Any(p => p.LimitScope == LimitScope.PER_DAY);
        long nextReset = isChapter ? GameDayHelper.StartOfNextMonth(nowMs) : isDaily ? GameDayHelper.StartOfDay(nowMs) + (long)TimeSpan.FromDays(1).TotalMilliseconds : 0;
        Gacha gacha = new()
        {
            GachaId = stepUp ? entry.StepGachaId(step) : entry.GachaId,
            GachaLabelType = (int)entry.LabelType,
            GachaModeType = (int)entry.ModeType,
            GachaAutoResetType = (int)(isChapter ? GachaAutoResetType.MONTHLY : isDaily ? GachaAutoResetType.DAILY : GachaAutoResetType.NONE),
            GachaAutoResetPeriod = 0,
            NextAutoResetDatetime = Timestamp.FromDateTimeOffset(DateTimeOffset.FromUnixTimeMilliseconds(nextReset)),
            IsUserGachaUnlock = true,
            StartDatetime = Timestamp.FromDateTimeOffset(DateTimeOffset.FromUnixTimeMilliseconds(start)),
            EndDatetime = Timestamp.FromDateTimeOffset(DateTimeOffset.FromUnixTimeMilliseconds(end)),
            RelatedMainQuestChapterId = entry.RelatedMainQuestChapterId,
            RelatedEventQuestChapterId = 0,
            PromotionMovieAssetId = 0,
            GachaMedalId = entry.Medal?.GachaMedalId ?? 0,
            GachaDecorationType = (int)entry.DecorationType,
            SortOrder = entry.SortOrder,
            IsInactive = false,
            InformationId = 0
        };

        gacha.GachaUnlockCondition.Add(new GachaUnlockCondition
        {
            GachaUnlockConditionType = (int)GachaUnlockConditionType.NONE,
            ConditionValue = 0
        });

        foreach (PricePhase p in entry.PricePhases.Where(p => !stepUp || p.StepNumber == step))
        {
            bool isEnabled = (!stepUp || p.StepNumber == CurrentStep(bannerState)) && !RoundsUsedUp(entry, bannerState);
            bool limited = p.Limit > 0 && entry.ModeType == GachaModeType.BASIC;
            int userExec = limited ? UsedExecs(userDb, entry.GachaId, p, nowMs) : 0;
            if (limited && userExec >= p.Limit)
                isEnabled = false;

            int price = PriceOf(entry, p);
            int regularPrice = RegularPriceOf(entry, p);
            GachaPricePhase phase = new()
            {
                GachaPricePhaseId = p.PhaseId,
                IsEnabled = isEnabled,
                EndDatetime = Timestamp.FromDateTimeOffset(DateTimeOffset.FromUnixTimeMilliseconds(end)),
                PriceType = (int)p.PriceType,
                PriceId = p.PriceId,
                Price = price,
                // The client strikes the regular price through whenever one is set, so only send it for a discount.
                RegularPrice = regularPrice == price ? 0 : regularPrice,
                DrawCount = p.DrawCount,
                LimitExecCount = p.Limit > 0 ? p.Limit : 999,
                UserExecCount = userExec,
                EachMaxExecCount = p.DrawCount,
                GachaOddsFixedRarity = new GachaOddsFixedRarity
                {
                    FixedRarityTypeLowerLimit = p.FixedRarityMin,
                    FixedCount = p.FixedCount
                },
                // The badge on the "Summon Again" button: a step-up's carries its step ("Step 2", with "Paid gems only" for a paid-gems step);
                // type 1 has no text, which leaves an empty bar (CalculatorGacha.CreateGachaBadgeLabelText).
                GachaBadgeType = BadgeTypeOf(entry, p, stepUp)
            };
            phase.GachaBonus.AddRange(p.Bonus.Select(b => new GachaBonus { PossessionType = (int)b.PossessionType, PossessionId = b.PossessionId, Count = b.Count }));
            gacha.GachaPricePhase.Add(phase);
        }

        // The client's two draw buttons are the first two phases of the list (GachaTopScreenPresenter.SetupGachaButtons), so a ticket
        // phase or a paid phase behind a used first-free one is only usable when it comes first: see PreferUsablePhases.
        if (entry.ModeType == GachaModeType.BASIC && !isDaily)
        {
            PreferUsablePhases(gacha.GachaPricePhase, userDb);
        }

        int boxNumber = bannerState?.BoxNumber > 0 ? bannerState.BoxNumber : 1;
        switch (entry.ModeType)
        {
            case GachaModeType.BOX:
                gacha.GachaModeBoxComposition = new GachaModeBoxComposition
                {
                    GachaBoxGroupId = entry.GachaId,
                    BoxNumber = boxNumber,
                    CurrentBoxNumber = boxNumber,
                    NaviCharacterCommentAssetName = NaviCommentAssetName,
                    GachaAssetName = entry.BannerAssetName,
                    GachaPricePhaseId = entry.PricePhases.Count > 0 ? entry.PricePhases[0].PhaseId : 0
                };
                if (entry.BoxSummon is BoxSummon box)
                {
                    gacha.GachaModeBoxComposition.PromotionGachaOddsItem.AddRange(BuildBoxPromotionItems(box, bannerState, nowMs));
                }

                break;
            case GachaModeType.STEPUP:
                gacha.GachaModeStepupComposition = new GachaModeStepupComposition
                {
                    GachaStepGroupId = entry.GachaId,
                    StepNumber = step,
                    CurrentStepNumber = CurrentStep(bannerState),
                    NaviCharacterCommentAssetName = NaviCommentAssetName,
                    GachaAssetName = entry.BannerAssetName,

                    // The client opens on the overview page only while this is 1 and the step is 1: the first round.
                    CurrentLoopCount = entry.MaxRounds > 0 ? Math.Min((bannerState?.LoopCount ?? 0) + 1, entry.MaxRounds) : (bannerState?.LoopCount ?? 0) + 1
                };

                // A step that ends in a featured costume shows the featured items.
                if (entry.PricePhases.Any(p => p.StepNumber == step && p.Guarantee?.Kind == TierKind.COSTUME))
                {
                    gacha.GachaModeStepupComposition.PromotionGachaOddsItem.AddRange(BuildFeaturedPromotionItems(catalog, entry));
                }

                break;
            default:
                gacha.GachaModeBasic = new GachaModeBasic
                {
                    NaviCharacterCommentAssetName = NaviCommentAssetName,
                    GachaAssetName = entry.BannerAssetName
                };
                gacha.GachaModeBasic.PromotionGachaOddsItem.AddRange(BuildFeaturedPromotionItems(catalog, entry));
                break;
        }

        return gacha;
    }

    #endregion

    #region Rolling

    /// <summary>
    /// Rolls the summons of a premium or step-up banner from its precomputed pools: the profile picks a tier, the tier's
    /// pool picks an item. The last summon of each execution is held to the phase's <see cref="SlotGuarantee"/> (its rarity,
    /// kind and the pool it draws from). Null when a summon lands on a tier with no item.
    /// </summary>
    private static List<PoolItem>? DrawPremium(GachaCatalog catalog, GachaEntry entry, PricePhase phase, int count, HashSet<int>? ownedCostumes)
    {
        BannerSetup setup = catalog.SetupOf(entry.GachaId);
        RateProfile profile = phase.Profile ?? setup.Profile;
        BannerPools? pools = catalog.PoolsFor(entry.GachaId, phase.WeaponAttribute, phase.FeaturedOnly);
        if (pools == null)
        {
            return null;
        }

        Dictionary<TierKey, TierPool> tiers = new(pools.UnboostedTiers ?? pools.Tiers);
        TierPool? held = pools.GuaranteedSlotPool(phase.Guarantee);
        TierKey costumeTier = new(RarityType.SS_RARE, TierKind.COSTUME);
        TierPool? fullCostumePool = tiers.GetValueOrDefault(costumeTier);
        int batch = Math.Max(1, phase.DrawCount);

        List<PoolItem> result = new(count);
        for (int i = 0; i < count; i++)
        {
            bool isGuaranteeSlot = phase.FixedCount > 0 && i % batch >= batch - phase.FixedCount;
            RateTier tier = profile.RollTier(Random.Shared.NextDouble(), isGuaranteeSlot ? (RarityType)phase.FixedRarityMin : 0, isGuaranteeSlot ? phase.Guarantee?.Kind : null);

            // An "unacquired 4-star" banner leaves out owned and just-drawn costumes (all of them again once none are
            // left), always worked out from the full pool.
            if (ownedCostumes != null && fullCostumePool != null)
            {
                tiers[costumeTier] = fullCostumePool.ExceptOwned(ownedCostumes);
            }

            TierPool? slotHeld = isGuaranteeSlot && held != null ? (ownedCostumes != null ? held.ExceptOwned(ownedCostumes) : held) : null;
            PoolItem? item = slotHeld != null ? slotHeld.PickItem(Random.Shared.NextDouble(), Random.Shared) : PickFromPool(tier, tiers);
            if (item is not { } picked)
            {
                return null;
            }

            if (ownedCostumes != null && picked.PossessionType == (int)PossessionType.COSTUME)
            {
                ownedCostumes.Add(picked.PossessionId);
            }

            result.Add(picked);
        }

        return result;
    }

    /// <summary>
    /// An item of the tier. An empty tier (the validator reports it) falls back to a weapon of the same rarity, then to a
    /// 2-star weapon; null when even that is empty, and the draw is refused.
    /// </summary>
    private static PoolItem? PickFromPool(RateTier tier, Dictionary<TierKey, TierPool> tiers)
    {
        TierPool pool = tiers.GetValueOrDefault(tier.Key, TierPool.Empty);
        if (pool.IsEmpty && tier.Kind == TierKind.COSTUME)
            pool = tiers.GetValueOrDefault(new TierKey(tier.Rarity, TierKind.WEAPON), TierPool.Empty);
        if (pool.IsEmpty)
            pool = tiers.GetValueOrDefault(new TierKey(RarityType.RARE, TierKind.WEAPON), TierPool.Empty);

        return pool.IsEmpty ? null : pool.PickItem(Random.Shared.NextDouble(), Random.Shared);
    }

    #endregion

    #region Helpers

    private static EntitySGachaBannerState? FindBannerState(DarkUserMemoryDatabase userDb, int gachaId)
        => userDb.EntitySGachaBannerState.FirstOrDefault(bs => bs.GachaId == gachaId);

    private static EntitySGachaBannerState GetOrCreateBannerState(DarkUserMemoryDatabase userDb, int gachaId)
    {
        EntitySGachaBannerState? bs = FindBannerState(userDb, gachaId);
        if (bs != null) return bs;

        bs = new EntitySGachaBannerState
        {
            UserId = userDb.UserId,
            GachaId = gachaId,
            BoxNumber = 1,
            StepNumber = 1
        };
        userDb.EntitySGachaBannerState.Add(bs);
        return bs;
    }

    #endregion
}
