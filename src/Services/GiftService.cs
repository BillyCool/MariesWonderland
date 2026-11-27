using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using MariesWonderland.Data;
using MariesWonderland.Extensions;
using MariesWonderland.Helpers;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Gift;

namespace MariesWonderland.Services;

public class GiftService(UserDataStore store, DarkMasterMemoryDatabase masterDb, GameConfig gameConfig, TimeProvider timeProvider) : MariesWonderland.Proto.Gift.GiftService.GiftServiceBase
{
    private readonly UserDataStore _store = store;
    private readonly DarkMasterMemoryDatabase _masterDb = masterDb;
    private readonly GameConfig _gameConfig = gameConfig;
    private readonly TimeProvider _timeProvider = timeProvider;

    /// <summary>
    /// Claims inbox gifts by UUID, in request order: grants their contents and marks them received with the current
    /// timestamp. A gift past its expiry date is not granted and comes back in <c>ExpiredGiftUuid</c>. A gift that would
    /// take the player past a possession limit (a material already at 99999, say) is left unclaimed and reported in
    /// <c>OverflowGiftUuid</c>; the rest of the batch still goes through.
    /// </summary>
    public override Task<ReceiveGiftResponse> ReceiveGift(ReceiveGiftRequest request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);
        long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        Dictionary<string, EntitySUserGift> unreceived = userDb.EntitySUserGift
            .Where(g => g.UserId == userId && g.ReceivedDatetime == 0)
            .ToDictionary(g => g.UserGiftUuid);

        ReceiveGiftResponse response = new();
        foreach (string uuid in request.UserGiftUuid.Distinct())
        {
            if (!unreceived.TryGetValue(uuid, out EntitySUserGift? gift))
            {
                continue;
            }
            if (IsExpired(gift, nowMs))
            {
                response.ExpiredGiftUuid.Add(uuid);
                continue;
            }
            if (PossessionLimitHelper.WouldExceed(userDb, _gameConfig, (PossessionType)gift.PossessionType, gift.PossessionId, gift.Count))
            {
                response.OverflowGiftUuid.Add(uuid);
                continue;
            }

            PossessionHelper.GrantPossession(userDb, (PossessionType)gift.PossessionType, gift.PossessionId, gift.Count, _masterDb, nowMs);
            gift.ReceivedDatetime = nowMs;
            response.ReceivedGiftUuid.Add(uuid);
        }

        return Task.FromResult(response);
    }

    /// <summary>
    /// One page of the unclaimed gifts that haven't expired, filtered by reward kind and time limit, newest first (or
    /// oldest first). A cursor is the 1-based position of the page's first gift; the client sends back the next or
    /// previous cursor of the page it shows.
    /// </summary>
    public override Task<GetGiftListResponse> GetGiftList(GetGiftListRequest request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);
        long nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        List<EntitySUserGift> listed = [.. ListableGifts(userDb, userId, nowMs)
            .Where(g => MatchesKind(g, request.RewardKindType) && MatchesExpiration(g, (GiftExpirationFilterType)request.ExpirationType))];
        listed.Sort((a, b) =>
        {
            int order = a.GrantDatetime.CompareTo(b.GrantDatetime);
            if (order == 0)
            {
                order = string.CompareOrdinal(a.UserGiftUuid, b.UserGiftUuid);
            }
            return request.IsAscendingSort ? order : -order;
        });

        int pageSize = request.GetCount > 0 ? request.GetCount : Math.Max(listed.Count, 1);
        long cursor = request.NextCursor > 0 ? request.NextCursor : request.PreviousCursor;
        int start = cursor > 0 && cursor <= listed.Count ? (int)cursor - 1 : 0;

        GetGiftListResponse response = new()
        {
            TotalPageCount = PageCount(listed.Count, request.GetCount),
            NextCursor = start + pageSize < listed.Count ? start + pageSize + 1 : 0,
            PreviousCursor = start > 0 ? Math.Max(start - pageSize, 0) + 1 : 0
        };

        foreach (EntitySUserGift gift in listed.Skip(start).Take(pageSize))
        {
            NotReceivedGift item = new()
            {
                GiftCommon = ToProtoGiftCommon(gift),
                UserGiftUuid = gift.UserGiftUuid
            };
            if (gift.ExpirationDatetime > 0)
            {
                item.ExpirationDatetime = Timestamp.FromDateTimeOffset(
                    DateTimeOffset.FromUnixTimeMilliseconds(gift.ExpirationDatetime));
            }
            response.Gift.Add(item);
        }

        return Task.FromResult(response);
    }

    /// <summary>The unclaimed gifts that can still be claimed: not received and not past their expiry date.</summary>
    public static IEnumerable<EntitySUserGift> ListableGifts(DarkUserMemoryDatabase userDb, long userId, long nowMs)
        => userDb.EntitySUserGift.Where(g => g.UserId == userId && g.ReceivedDatetime == 0 && !IsExpired(g, nowMs));

    private static bool IsExpired(EntitySUserGift gift, long nowMs) => gift.ExpirationDatetime > 0 && gift.ExpirationDatetime <= nowMs;

    private static bool MatchesExpiration(EntitySUserGift gift, GiftExpirationFilterType filter) => filter switch
    {
        GiftExpirationFilterType.ONLY_EXPIRE => gift.ExpirationDatetime > 0,
        GiftExpirationFilterType.ONLY_NOT_EXPIRE => gift.ExpirationDatetime == 0,
        _ => true
    };

    /// <summary>Whether the gift is of one of the reward kinds asked for (none, or NONE, means every kind).</summary>
    private bool MatchesKind(EntitySUserGift gift, IEnumerable<int> kinds)
    {
        List<GiftRewardKindFilterType> wanted = [.. kinds.Select(k => (GiftRewardKindFilterType)k)];
        return wanted.Count == 0 || wanted.Contains(GiftRewardKindFilterType.NONE) || wanted.Contains(KindOf(gift));
    }

    private GiftRewardKindFilterType KindOf(EntitySUserGift gift) => (PossessionType)gift.PossessionType switch
    {
        PossessionType.FREE_GEM or PossessionType.PAID_GEM => GiftRewardKindFilterType.GEM,
        PossessionType.CONSUMABLE_ITEM when gift.PossessionId == _gameConfig.ConsumableItemIdForGold => GiftRewardKindFilterType.GOLD,
        PossessionType.WEAPON or PossessionType.WEAPON_ENHANCED => GiftRewardKindFilterType.WEAPON,
        PossessionType.COMPANION or PossessionType.COMPANION_ENHANCED => GiftRewardKindFilterType.COMPANION,
        PossessionType.PARTS or PossessionType.PARTS_ENHANCED => GiftRewardKindFilterType.PARTS,
        PossessionType.MATERIAL => GiftRewardKindFilterType.MATERIAL,
        PossessionType.COSTUME or PossessionType.COSTUME_ENHANCED => GiftRewardKindFilterType.COSTUME,
        _ => GiftRewardKindFilterType.OTHER
    };

    /// <summary>Returns the history of previously claimed gifts.</summary>
    public override Task<GetGiftReceiveHistoryListResponse> GetGiftReceiveHistoryList(Empty request, ServerCallContext context)
    {
        long userId = context.GetUserId();
        DarkUserMemoryDatabase userDb = _store.GetOrCreate(userId);

        GetGiftReceiveHistoryListResponse response = new();

        foreach (EntitySUserGift gift in userDb.EntitySUserGift.Where(g => g.UserId == userId && g.ReceivedDatetime != 0))
        {
            response.Gift.Add(new ReceivedGift
            {
                GiftCommon = ToProtoGiftCommon(gift),
                ReceivedDatetime = Timestamp.FromDateTimeOffset(
                    DateTimeOffset.FromUnixTimeMilliseconds(gift.ReceivedDatetime))
            });
        }

        return Task.FromResult(response);
    }

    /// <summary>Converts a server-side gift entity to the proto GiftCommon message.</summary>
    private static GiftCommon ToProtoGiftCommon(EntitySUserGift gift)
    {
        GiftCommon common = new()
        {
            PossessionType = gift.PossessionType,
            PossessionId = gift.PossessionId,
            Count = gift.Count,
            DescriptionGiftTextId = gift.DescriptionGiftTextId,
            EquipmentData = gift.EquipmentData.Length > 0
                ? ByteString.CopyFrom(gift.EquipmentData)
                : ByteString.Empty
        };
        if (gift.GrantDatetime > 0)
        {
            common.GrantDatetime = Timestamp.FromDateTimeOffset(
                DateTimeOffset.FromUnixTimeMilliseconds(gift.GrantDatetime));
        }
        return common;
    }

    /// <summary>Calculates the total number of pages given item count and page size.</summary>
    private static int PageCount(int total, int pageSize)
    {
        if (total == 0) return 0;
        if (pageSize <= 0) return 1;
        int pages = total / pageSize;
        if (total % pageSize != 0) pages++;
        return pages;
    }
}

