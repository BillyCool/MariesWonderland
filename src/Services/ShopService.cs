using MariesWonderland.Constants;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using MariesWonderland.Data;
using MariesWonderland.Extensions;
using MariesWonderland.Helpers;
using MariesWonderland.Missions;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Shop;

namespace MariesWonderland.Services;

public class ShopService(UserDataStore store, DarkMasterMemoryDatabase masterDb, GameConfig gameConfig, MissionTracker missions, TimeProvider timeProvider) : MariesWonderland.Proto.Shop.ShopService.ShopServiceBase
{
    private readonly UserDataStore _store = store;
    private readonly DarkMasterMemoryDatabase _masterDb = masterDb;
    private readonly GameConfig _gameConfig = gameConfig;
    private readonly MissionTracker _missions = missions;
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>Purchases shop items: deducts currency, grants item contents and effects, and updates purchase history.</summary>
    public override Task<BuyResponse> Buy(BuyRequest request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);
        long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        ShopType shopType = _masterDb.EntityMShop.FirstOrDefault(s => s.ShopId == request.ShopId)?.ShopType ?? ShopType.UNKNOWN;

        ResetExpiredStock(userDb, nowMs);

        foreach ((int shopItemId, int qty) in request.ShopItems)
        {
            // Validate item exists in master data
            EntityMShopItem? item = _masterDb.EntityMShopItem.FirstOrDefault(i => i.ShopItemId == shopItemId);
            if (item == null) { continue; }

            // Skip an item that would go past its stock limit
            if (ExceedsStock(userDb, item, qty)) { continue; }

            // Deduct the total price; skip this item if funds are insufficient
            int totalPrice = item.Price * qty;
            if (!DeductPrice(userDb, item.PriceType, item.PriceId, totalPrice)) { continue; }

            // Grant all possession contents for this shop item
            List<EntityMShopItemContentPossession> contents = [.. _masterDb.EntityMShopItemContentPossession
                .Where(c => c.ShopItemId == shopItemId)];

            foreach (EntityMShopItemContentPossession content in contents)
            {
                GrantShopPossession(userDb, content.PossessionType, content.PossessionId, content.Count * qty, nowMs);
            }

            // Apply side effects (e.g., stamina recovery)
            ApplyContentEffects(userDb, shopItemId, qty, nowMs);

            // Track purchase count
            EntityIUserShopItem? shopItem = userDb.EntityIUserShopItem.FirstOrDefault(s => s.ShopItemId == shopItemId);
            if (shopItem == null)
            {
                shopItem = new EntityIUserShopItem { UserId = userId, ShopItemId = shopItemId };
                userDb.EntityIUserShopItem.Add(shopItem);
            }
            shopItem.BoughtCount += qty;
            shopItem.LatestBoughtCountChangedDatetime = nowMs;

            // Each item bought counts: 5 of one item is 5 purchases (user-confirmed).
            _missions.RecordShopBuy(userDb, shopType, qty, nowMs);
        }

        return Task.FromResult(new BuyResponse());
    }

    /// <summary>
    /// Returns the sorted item shop pool (item IDs) from the ITEM_SHOP group's cell layout.
    /// </summary>
    private List<int> GetItemShopPool()
    {
        EntityMShop? itemShop = _masterDb.EntityMShop.FirstOrDefault(s => s.ShopGroupType == ShopGroupType.ITEM_SHOP);
        if (itemShop == null) { return []; }

        Dictionary<int, int> cellIdToItemId = _masterDb.EntityMShopItemCell
            .ToDictionary(c => c.ShopItemCellId, c => c.ShopItemId);

        return [.. _masterDb.EntityMShopItemCellGroup
            .Where(cg => cg.ShopItemCellGroupId == itemShop.ShopItemCellGroupId)
            .OrderBy(cg => cg.SortOrder)
            .Select(cg => cellIdToItemId.GetValueOrDefault(cg.ShopItemCellId))
            .Where(id => id != 0)];
    }

    /// <summary>The stock limit of a shop item, or null when it has none.</summary>
    private EntityMShopItemLimitedStock? FindStock(EntityMShopItem item) =>
        item.ShopItemLimitedStockId > 0
            ? _masterDb.EntityMShopItemLimitedStock.FirstOrDefault(s => s.ShopItemLimitedStockId == item.ShopItemLimitedStockId)
            : null;

    /// <summary>True when buying <paramref name="qty"/> more would go past the item's stock limit.</summary>
    private bool ExceedsStock(DarkUserMemoryDatabase userDb, EntityMShopItem item, int qty)
    {
        EntityMShopItemLimitedStock? stock = FindStock(item);
        if (stock == null)
        {
            return false;
        }

        int bought = userDb.EntityIUserShopItem.FirstOrDefault(s => s.ShopItemId == item.ShopItemId)?.BoughtCount ?? 0;
        return bought + qty > stock.MaxCount;
    }

    /// <summary>
    /// Gives back the stock of limited items whose reset has passed since their last purchase. Daily stock resets at
    /// the game day, or at the game week when its period is 7 days (the only periods in the data are 1 and 7); monthly
    /// stock at the game month.
    /// </summary>
    private void ResetExpiredStock(DarkUserMemoryDatabase userDb, long nowMs)
    {
        foreach (EntityIUserShopItem shopItem in userDb.EntityIUserShopItem.Where(s => s.BoughtCount > 0))
        {
            EntityMShopItem? item = _masterDb.EntityMShopItem.FirstOrDefault(i => i.ShopItemId == shopItem.ShopItemId);
            EntityMShopItemLimitedStock? stock = item == null ? null : FindStock(item);
            if (stock == null)
            {
                continue;
            }

            long boundary = stock.ShopItemAutoResetType switch
            {
                AutoResetType.DAILY => stock.ShopItemAutoResetPeriod >= 7 ? GameDayHelper.StartOfWeek(nowMs) : GameDayHelper.StartOfDay(nowMs),
                AutoResetType.MONTHLY => GameDayHelper.StartOfMonth(nowMs),
                _ => 0
            };

            if (shopItem.LatestBoughtCountChangedDatetime < boundary)
            {
                shopItem.BoughtCount = 0;
            }
        }
    }

    /// <summary>Returns an empty response. CESA age-rating spending limits not yet implemented.</summary>
    public override Task<GetCesaLimitResponse> GetCesaLimit(Empty request, ServerCallContext context)
    {
        return Task.FromResult(new GetCesaLimitResponse());
    }

    /// <summary>Refreshes the replaceable item shop lineup. Initializes slots on first call; resets purchase counts when gems are spent to refresh.</summary>
    public override Task<RefreshResponse> RefreshUserData(RefreshRequest request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);
        long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        ResetExpiredStock(userDb, nowMs);

        List<int> itemShopPool = GetItemShopPool();

        if (!userDb.EntityIUserShopReplaceableLineup.Any(l => l.UserId == userId) && itemShopPool.Count > 0)
        {
            for (int i = 0; i < itemShopPool.Count; i++)
            {
                int slot = i + 1;
                userDb.EntityIUserShopReplaceableLineup.Add(new EntityIUserShopReplaceableLineup
                {
                    UserId = userId,
                    SlotNumber = slot,
                    ShopItemId = itemShopPool[i],
                });
            }
        }

        // The refresh count starts over with the daily reset.
        EntityIUserShopReplaceable? replaceable = userDb.EntityIUserShopReplaceable.FirstOrDefault(r => r.UserId == userId);
        if (replaceable != null && replaceable.LineupUpdateCount > 0 && GameDayHelper.IsBeforeToday(replaceable.LatestLineupUpdateDatetime, nowMs))
        {
            replaceable.LineupUpdateCount = 0;
        }

        if (request.IsGemUsed)
        {
            if (replaceable == null)
            {
                replaceable = new EntityIUserShopReplaceable { UserId = userId };
                userDb.EntityIUserShopReplaceable.Add(replaceable);
            }

            // The price for the refreshes made so far today, as the client shows it (the first is free).
            int price = _masterDb.EntityMShopReplaceableGem
                .Where(g => g.LineupUpdateCountLowerLimit <= replaceable.LineupUpdateCount)
                .OrderByDescending(g => g.LineupUpdateCountLowerLimit)
                .FirstOrDefault()?.NecessaryGem ?? 0;
            if (price > 0 && !DeductPrice(userDb, PriceType.GEM, 0, price))
            {
                throw GameError.Refuse(ShopErrors.NotEnoughGemsToRefresh);
            }

            replaceable.LineupUpdateCount++;
            replaceable.LatestLineupUpdateDatetime = nowMs;

            foreach (int itemId in itemShopPool)
            {
                EntityIUserShopItem? si = userDb.EntityIUserShopItem.FirstOrDefault(s => s.ShopItemId == itemId);
                if (si != null)
                {
                    si.BoughtCount = 0;
                }
            }
        }

        return Task.FromResult(new RefreshResponse());
    }

    /// <summary>Creates a purchase transaction for real-money IAP: deducts currency, grants contents and effects, and returns a transaction ID.</summary>
    public override Task<CreatePurchaseTransactionResponse> CreatePurchaseTransaction(CreatePurchaseTransactionRequest request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);
        long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        ResetExpiredStock(userDb, nowMs);

        EntityMShopItem? item = _masterDb.EntityMShopItem.FirstOrDefault(i => i.ShopItemId == request.ShopItemId);
        if (item != null && !ExceedsStock(userDb, item, 1))
        {
            DeductPrice(userDb, item.PriceType, item.PriceId, item.Price);

            List<EntityMShopItemContentPossession> contents = [.. _masterDb.EntityMShopItemContentPossession
                .Where(c => c.ShopItemId == request.ShopItemId)];

            foreach (EntityMShopItemContentPossession content in contents)
            {
                GrantShopPossession(userDb, content.PossessionType, content.PossessionId, content.Count, nowMs);
            }

            ApplyContentEffects(userDb, request.ShopItemId, 1, nowMs);

            EntityIUserShopItem? shopItem = userDb.EntityIUserShopItem.FirstOrDefault(s => s.ShopItemId == request.ShopItemId);
            if (shopItem == null)
            {
                shopItem = new EntityIUserShopItem { UserId = userId, ShopItemId = request.ShopItemId };
                userDb.EntityIUserShopItem.Add(shopItem);
            }
            shopItem.BoughtCount++;
            shopItem.LatestBoughtCountChangedDatetime = nowMs;
        }

        string txId = $"tx_{userId}_{request.ShopItemId}_{nowMs}";

        return Task.FromResult(new CreatePurchaseTransactionResponse
        {
            PurchaseTransactionId = txId,
        });
    }

    /// <summary>Returns an empty response. Google Play Store IAP verification not yet implemented.</summary>
    public override Task<PurchaseGooglePlayStoreProductResponse> PurchaseGooglePlayStoreProduct(PurchaseGooglePlayStoreProductRequest request, ServerCallContext context)
    {
        return Task.FromResult(new PurchaseGooglePlayStoreProductResponse());
    }

    /// <summary>
    /// Deducts the given price from the user's balance. Returns false if insufficient funds.
    /// GEM deducts free gems first, then paid gems. PAID_GEM deducts paid gems only.
    /// CONSUMABLE_ITEM deducts from the consumable with PriceId.
    /// </summary>
    private static bool DeductPrice(DarkUserMemoryDatabase userDb, PriceType priceType, int priceId, int amount)
    {
        switch (priceType)
        {
            case PriceType.GEM:
                {
                    EntityIUserGem? gem = userDb.EntityIUserGem.FirstOrDefault();
                    if (gem == null || gem.FreeGem + gem.PaidGem < amount) { return false; }
                    int fromFree = Math.Min(gem.FreeGem, amount);
                    gem.FreeGem -= fromFree;
                    gem.PaidGem -= amount - fromFree;
                    return true;
                }
            case PriceType.PAID_GEM:
                {
                    EntityIUserGem? gem = userDb.EntityIUserGem.FirstOrDefault();
                    if (gem == null || gem.PaidGem < amount) { return false; }
                    gem.PaidGem -= amount;
                    return true;
                }
            case PriceType.CONSUMABLE_ITEM:
                {
                    EntityIUserConsumableItem? item = userDb.EntityIUserConsumableItem.FirstOrDefault(c => c.ConsumableItemId == priceId);
                    if (item == null || item.Count < amount) { return false; }
                    item.Count -= amount;
                    return true;
                }
            default:
                return true;
        }
    }

    /// <summary>
    /// Grants a shop possession to the user. For costumes already owned, grants duplication
    /// exchange items instead. All other types delegate to PossessionHelper.Apply.
    /// </summary>
    private void GrantShopPossession(DarkUserMemoryDatabase userDb, PossessionType possessionType, int possessionId, int count, long nowMs)
    {
        if (possessionType is PossessionType.COSTUME or PossessionType.COSTUME_ENHANCED
            && userDb.EntityIUserCostume.Any(c => c.CostumeId == possessionId))
        {
            foreach (EntityMCostumeDuplicationExchangePossessionGroup exchange in _masterDb.EntityMCostumeDuplicationExchangePossessionGroup
                .Where(e => e.CostumeId == possessionId))
            {
                PossessionHelper.GrantPossession(userDb, exchange.PossessionType, exchange.PossessionId, exchange.Count * count, _masterDb, nowMs);
            }
            return;
        }

        PossessionHelper.GrantPossession(userDb, possessionType, possessionId, count, _masterDb, nowMs);
    }

    /// <summary>Applies side-effect content from a shop item purchase: granted mission groups and stamina recovery.</summary>
    private void ApplyContentEffects(DarkUserMemoryDatabase userDb, int shopItemId, int qty, long nowMs)
    {
        foreach (EntityMShopItemContentMission contentMission in _masterDb.EntityMShopItemContentMission.Where(m => m.ShopItemId == shopItemId))
        {
            _missions.GrantGroup(userDb, contentMission.MissionGroupId, nowMs);
        }

        List<EntityMShopItemContentEffect> effects = [.. _masterDb.EntityMShopItemContentEffect
            .Where(e => e.ShopItemId == shopItemId)];

        EntityIUserStatus? userStatus = userDb.EntityIUserStatus.FirstOrDefault(s => s.UserId == userDb.UserId);
        if (userStatus == null) { return; }

        EntityMUserLevel? levelData = _masterDb.EntityMUserLevel.FirstOrDefault(l => l.UserLevel == userStatus.Level);
        int maxStaminaMillis = (levelData?.MaxStamina ?? 0) * 1000;

        if (effects.Any(e => e.EffectTargetType == EffectTargetType.STAMINA_RECOVERY))
        {
            // Keep regeneration pending until now before the recovery is added.
            StaminaHelper.SettleRegeneration(userStatus, _masterDb, _gameConfig, nowMs);
        }

        foreach (EntityMShopItemContentEffect effect in effects)
        {
            if (effect.EffectTargetType != EffectTargetType.STAMINA_RECOVERY) { continue; }

            int effectMillis = effect.EffectValueType switch
            {
                EffectValueType.FIXED_VALUE => effect.EffectValue,
                EffectValueType.PERMIL_VALUE => maxStaminaMillis > 0 ? effect.EffectValue * maxStaminaMillis / 1000 : 0,
                _ => 0
            };

            // Recovery may go past the level's maximum, up to the stamina possession limit.
            userStatus.StaminaMilliValue = (int)Math.Min((long)userStatus.StaminaMilliValue + (long)effectMillis * qty, _gameConfig.StaminaMaxCount * 1000L);
            userStatus.StaminaUpdateDatetime = nowMs;
        }
    }
}
