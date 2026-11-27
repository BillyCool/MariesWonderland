using MariesWonderland.Configuration;
using MariesWonderland.Constants;
using MariesWonderland.Data;
using MariesWonderland.Interceptors;
using MariesWonderland.Models.Entities;
using MariesWonderland.Persistence;
using MariesWonderland.Models.Type;
using MariesWonderland.Proto.Tutorial;
using MariesWonderland.Proto.User;
using MariesWonderland.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Grpc.Core;
using MariesWonderland.Missions;
using TutorialServiceImpl = MariesWonderland.Services.TutorialService;
using UserServiceImpl = MariesWonderland.Services.UserService;

namespace MariesWonderland.Tests.Persistence;

/// <summary>
/// The SQLite user database: the real save round trip, request changes written through the diff interceptor,
/// users, devices, sessions and shared prizes surviving a restart, idle eviction, and recovery from drift.
/// </summary>
public sealed class UserPersistenceTests : IDisposable
{
    private const long UserId = 42;
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"mw-users-{Guid.NewGuid():N}.db");
    private readonly EfUserPersistence _persistence;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero));

    public UserPersistenceTests()
    {
        Microsoft.EntityFrameworkCore.DbContextOptions<SqliteUserDbContext> options = SqliteUserDbContext.OptionsFor($"Data Source={_path}");
        _persistence = new EfUserPersistence(() => new SqliteUserDbContext(options));
        _persistence.MigrateDatabase();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    /// <summary>A server restart: a new store over the same database.</summary>
    private UserDataStore NewStore() => new(_time, _persistence, NullLogger<UserDataStore>.Instance);

    /// <summary>Every row of every table, as JSON, order aside.</summary>
    private static Dictionary<string, List<string>> Rows(DarkUserMemoryDatabase db)
        => UserTables.All.ToDictionary(
            t => t.Name,
            t => ((System.Collections.IEnumerable)t.Property.GetValue(db)!).Cast<object>()
                .Select(r => System.Text.Json.JsonSerializer.Serialize(r, r.GetType())).Order().ToList());

    [Fact]
    public void RealSave_RoundTripsThroughTheDatabase()
    {
        DarkUserMemoryDatabase save = new UserDataSeeder(Options.Create(new ServerOptions { Data = new DataOptions { UserDataPath = "Data/UserData" } })).LoadFromFiles();
        save.UserId = save.EntityIUser.Single().UserId;

        _persistence.ReplaceUser(save);
        DarkUserMemoryDatabase loaded = _persistence.LoadUser(save.UserId)!;

        Dictionary<string, List<string>> expected = Rows(save);
        Dictionary<string, List<string>> actual = Rows(loaded);
        Assert.All(expected.Keys, table => Assert.True(expected[table].SequenceEqual(actual[table]), $"{table} differs"));
        Assert.True(expected.Values.Sum(r => r.Count) > 10_000);
    }

    [Fact]
    public async Task RequestChanges_AreWrittenAndSurviveARestart()
    {
        UserDataStore store = NewStore();
        DarkUserMemoryDatabase userDb = store.GetOrCreate(UserId);
        userDb.EntityIUserMaterial.AddRange(
            new EntityIUserMaterial { UserId = UserId, MaterialId = 1, Count = 5 },
            new EntityIUserMaterial { UserId = UserId, MaterialId = 2, Count = 7 });
        store.ReplaceUser(UserId, userDb);

        UserLockInterceptor locks = new(store);
        DiffInterceptor diffs = new(store, NullLogger<DiffInterceptor>.Instance);
        // Add, change and remove rows in a client table and a server-only one with a JSON column.
        await locks.UnaryServerHandler(new SetUserNameRequest(), FakeServerCallContext.For(UserId), (request, context) =>
            diffs.UnaryServerHandler(request, context, (_, _) =>
            {
                DarkUserMemoryDatabase db = store.GetOrCreate(UserId);
                db.EntityIUserMaterial.Single(m => m.MaterialId == 1).Count = 6;
                db.EntityIUserMaterial.RemoveAll(m => m.MaterialId == 2);
                db.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = 3, Count = 1 });
                db.EntitySGachaBannerState.Add(new EntitySGachaBannerState { UserId = UserId, GachaId = 300001, BoxDrewCounts = { [0] = 2, [5] = 1 } });
                return Task.FromResult(new SetUserNameResponse());
            }));

        Assert.True(NewStore().TryGet(UserId, out DarkUserMemoryDatabase reloaded));
        Assert.Equal([(1, 6), (3, 1)], reloaded.EntityIUserMaterial.OrderBy(m => m.MaterialId).Select(m => (m.MaterialId, m.Count)));
        EntitySGachaBannerState banner = Assert.Single(reloaded.EntitySGachaBannerState);
        Assert.Equal(new Dictionary<int, int> { [0] = 2, [5] = 1 }, banner.BoxDrewCounts);
    }

    [Fact]
    public async Task StarterDeck_IsWrittenAndSurvivesARestart()
    {
        UserDataStore store = NewStore();
        DarkUserMemoryDatabase userDb = store.GetOrCreate(UserId);
        userDb.EntityIUserCostume.Add(new EntityIUserCostume { UserId = UserId, UserCostumeUuid = "starter-costume", CostumeId = GameConstants.StartingDeckCostumeId });
        userDb.EntityIUserWeapon.Add(new EntityIUserWeapon { UserId = UserId, UserWeaponUuid = "starter-weapon", WeaponId = GameConstants.StartingDeckWeaponId });
        store.ReplaceUser(UserId, userDb);

        TutorialServiceImpl service = new(store, new DarkMasterMemoryDatabase(), new GameConfig(), _time);
        UserLockInterceptor locks = new(store);
        DiffInterceptor diffs = new(store, NullLogger<DiffInterceptor>.Instance);
        SetTutorialProgressRequest tutorial = new() { TutorialType = (int)TutorialType.MENU_FIRST, ProgressPhase = 10 };
        await locks.UnaryServerHandler(tutorial, FakeServerCallContext.For(UserId), (request, context) =>
            diffs.UnaryServerHandler(request, context, (r, c) => service.SetTutorialProgress(r, c)));

        Assert.True(NewStore().TryGet(UserId, out DarkUserMemoryDatabase reloaded));
        EntityIUserDeck deck = Assert.Single(reloaded.EntityIUserDeck);
        Assert.Equal("", deck.UserDeckCharacterUuid02);
        Assert.Single(reloaded.EntityIUserDeckCharacter);
        Assert.Contains(reloaded.EntityIUserTutorialProgress, t => t.TutorialType == TutorialType.MENU_FIRST);
    }

    [Fact]
    public void BattleDetails_CanBeReadForOneQuestSinceItsStart()
    {
        UserDataStore store = NewStore();
        DateTime start = _time.GetUtcNow().UtcDateTime;
        store.RecordBattle(new EntitySBattleDetail { UserId = UserId, QuestId = 5, RecordedAt = start.AddMinutes(-10), MaxDamage = 1 });
        store.RecordBattle(new EntitySBattleDetail { UserId = UserId, QuestId = 5, RecordedAt = start.AddMinutes(1), MaxDamage = 2 });
        store.RecordBattle(new EntitySBattleDetail { UserId = UserId, QuestId = 8, RecordedAt = start.AddMinutes(2), MaxDamage = 3 });

        EntitySBattleDetail detail = Assert.Single(store.BattleDetails(UserId, 5, start));

        Assert.Equal(2, detail.MaxDamage);
    }

    [Fact]
    public void UsersDevicesAndSessions_SurviveARestart()
    {
        UserDataStore store = NewStore();
        (long userId, bool isNew) = store.RegisterOrGetUser("device-1", new DarkMasterMemoryDatabase());
        UserSession session = store.CreateSession(userId, TimeSpan.FromHours(24));
        Assert.True(isNew);

        UserDataStore restarted = NewStore();
        Assert.Equal((userId, false), restarted.RegisterOrGetUser("device-1", new DarkMasterMemoryDatabase()));
        Assert.True(restarted.TryResolveSession(session.SessionKey, out long sessionUserId));
        Assert.Equal(userId, sessionUserId);
        Assert.True(restarted.TryGet(userId, out DarkUserMemoryDatabase userDb));
        Assert.Equal(userId, Assert.Single(userDb.EntityIUser).UserId);

        long playerId = userDb.EntityIUser.Single().PlayerId;
        Assert.True(NewStore().TryGetByPlayerId(playerId, out DarkUserMemoryDatabase byPlayer));
        Assert.Equal(userId, byPlayer.UserId);

        _time.Advance(TimeSpan.FromHours(25));
        Assert.False(NewStore().TryResolveSession(session.SessionKey, out _));
    }

    [Fact]
    public void SharedPrizeClaims_SurviveARestart()
    {
        UserDataStore store = NewStore();
        Assert.True(store.TryClaimSharedPrize(200001, 0, stock: 2));
        Assert.True(store.TryClaimSharedPrize(200001, 0, stock: 2));

        UserDataStore restarted = NewStore();
        Assert.Equal(2, restarted.SharedPrizeClaimed(200001, 0));
        Assert.False(restarted.TryClaimSharedPrize(200001, 0, stock: 2));
    }

    [Fact]
    public void Friends_SurviveARestart()
    {
        long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        MariesWonderland.Friends.FriendLimits limits = new(100, 100, 100, 100, 100);
        UserDataStore store = NewStore();
        store.Friends.SendRequest(1, 2, now, limits);
        store.Friends.AcceptRequest(2, 1, now, limits);
        store.Friends.SendRequest(3, 1, now, limits);
        store.Friends.CheerFriend(1, 2, now, limits);
        store.Friends.ReceiveCheer(2, 1, now, limits);

        UserDataStore restarted = NewStore();
        Assert.True(restarted.Friends.AreFriends(2, 1));
        Assert.Equal([3L], restarted.Friends.PendingRequestSenders(1, now));
        Assert.Equal(new MariesWonderland.Friends.CheerStatus(false, false, true), restarted.Friends.CheersBetween(2, 1, now));
        Assert.Equal(MariesWonderland.Friends.FriendOutcome.CheerAlreadySent, restarted.Friends.CheerFriend(1, 2, now, limits));

        restarted.Friends.RemoveFriend(1, 2, now);
        Assert.False(NewStore().Friends.AreFriends(1, 2));
    }

    [Fact]
    public void Arena_SurvivesARestart_AndASettledSeasonDropsItsBots()
    {
        long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        MariesWonderland.Arena.ArenaSeason season = new(900, now - 1000, now + 60_000);
        MariesWonderland.Arena.ArenaDefense deck = new(5000, [101, 102], [1, 2], 101);
        MariesWonderland.Arena.ArenaEntry[] SeasonBots() =>
        [
            new() { UserId = MariesWonderland.Arena.ArenaBots.IdBase + 1, PlayerId = MariesWonderland.Arena.ArenaBots.IdBase + 1, Points = 30_000, BotName = "Pale Lark", DefenseCostumeIds = [201] },
        ];

        UserDataStore store = NewStore();
        store.Arena.EnterSeason(season, 1, 10, 20_000, deck, now, SeasonBots, out _);
        store.Arena.EnterSeason(season, 2, 20, 21_000, deck, now, SeasonBots, out _);
        store.Arena.NewMatching(900, 1, new Random(1), now);
        long opponent = store.Arena.MatchingOpponents(900, 1, now)[0].UserId;
        store.Arena.StartBattle(900, 1, opponent, deck, deck, now);
        MariesWonderland.Arena.ArenaFinish finish = store.Arena.FinishBattle(900, 1, opponent, true, now)!;

        UserDataStore restarted = NewStore();
        Assert.Equal(finish.AfterPoints, restarted.Arena.FindStanding(900, 1, now)!.Points);
        Assert.Equal([101, 102], restarted.Arena.FindStanding(900, 2, now)!.Defense.CostumeIds);
        Assert.Equal("Pale Lark", restarted.Arena.FindBot(MariesWonderland.Arena.ArenaBots.IdBase + 1, now)!.BotName);
        Assert.Single(restarted.Arena.BattleLog(900, 1, asAttacker: true, now));
        Assert.Single(restarted.Arena.WeeklyResults(1, now));

        long afterSeason = season.EndsAt + 1;
        restarted.Arena.FindStanding(900, 1, afterSeason);
        UserDataStore settled = NewStore();
        Assert.Null(settled.Arena.FindBot(MariesWonderland.Arena.ArenaBots.IdBase + 1, afterSeason));
        Assert.NotEqual(0, settled.Arena.FindStanding(900, 1, afterSeason)!.SeasonFinalRank);
        Assert.True(settled.Arena.WeeklyResults(1, afterSeason)[0].Closed);
    }

    [Fact]
    public void PlayerCards_AreReadFromTheDatabase()
    {
        UserDataStore store = NewStore();
        DarkUserMemoryDatabase userDb = new() { UserId = UserId };
        userDb.EntityIUser.Add(new EntityIUser { UserId = UserId, PlayerId = 777 });
        userDb.EntityIUserProfile.Add(new EntityIUserProfile { UserId = UserId, Name = "Saved", Message = "", FavoriteCostumeId = 10100 });
        userDb.EntityIUserStatus.Add(new EntityIUserStatus { UserId = UserId, Level = 33 });
        userDb.EntityIUserLogin.Add(new EntityIUserLogin { UserId = UserId, LastLoginDatetime = 123 });
        userDb.EntityIUserDeckTypeNote.Add(new EntityIUserDeckTypeNote { UserId = UserId, DeckType = DeckType.QUEST, MaxDeckPower = 5000 });
        userDb.EntityIUserDeckTypeNote.Add(new EntityIUserDeckTypeNote { UserId = UserId, DeckType = DeckType.PVP, MaxDeckPower = 9000 });
        store.ReplaceUser(UserId, userDb);

        UserDataStore restarted = NewStore();
        Assert.Equal(UserId, restarted.FindUserIdByPlayerId(777));
        Assert.Equal([new PlayerCard(UserId, 777, "Saved", 33, 10100, 5000, 123)], restarted.PlayerCards([UserId]));
        Assert.Single(restarted.PlayerCards());
    }

    [Fact]
    public void EvictIdle_DropsIdleUsersButNotBusyOnes_AndTheyLoadAgain()
    {
        UserDataStore store = NewStore();
        (long idle, _) = store.RegisterOrGetUser("device-idle", new DarkMasterMemoryDatabase());
        (long busy, _) = store.RegisterOrGetUser("device-busy", new DarkMasterMemoryDatabase());
        _time.Advance(TimeSpan.FromMinutes(31));

        using (store.Locks.TryAcquire(busy, TimeSpan.Zero))
        {
            Assert.Equal(1, store.EvictIdle(TimeSpan.FromMinutes(30)));
        }

        Assert.False(store.All.ContainsKey(idle));
        Assert.True(store.All.ContainsKey(busy));
        Assert.True(store.TryGet(idle, out DarkUserMemoryDatabase reloaded));
        Assert.Equal(idle, reloaded.EntityIUser.Single().UserId);
    }

    [Fact]
    public void BattleLog_IsWrittenStraightToTheDatabase_NotKeptOnTheUser()
    {
        UserDataStore store = NewStore();
        DarkUserMemoryDatabase userDb = store.GetOrCreate(UserId);
        store.RecordBattle(new EntitySBattleDetail { UserId = UserId, QuestId = 7, RecordedAt = _time.GetUtcNow().UtcDateTime, MaxDamage = 1234 });
        // Same key again: logged and skipped, not thrown.
        store.RecordBattle(new EntitySBattleDetail { UserId = UserId, QuestId = 7, RecordedAt = _time.GetUtcNow().UtcDateTime });

        EntitySBattleDetail saved = Assert.Single(NewStore().BattleDetails(UserId));
        Assert.Equal(1234, saved.MaxDamage);
        Assert.DoesNotContain(UserTables.All, t => t.RowType == typeof(EntitySBattleDetail));

        // Replacing the user (a save point load) leaves the log alone.
        store.ReplaceUser(UserId, userDb);
        Assert.Single(store.BattleDetails(UserId));
    }

    [Fact]
    public void SavePoints_SaveTestLoad_PutsTheUserBack()
    {
        string directory = Path.ChangeExtension(_path, null) + "-saves";
        try
        {
            UserDataStore store = NewStore();
            (long userId, _) = store.RegisterOrGetUser("device-save", new DarkMasterMemoryDatabase());
            UserSession session = store.CreateSession(userId, TimeSpan.FromHours(24));
            SavePoints savePoints = new(store, directory);

            Assert.Equal(userId, savePoints.SaveUser("before-test", null));

            // The test: changes made through a request.
            DarkUserMemoryDatabase userDb = store.GetOrCreate(userId);
            Dictionary<string, TableSnapshot> before = UserDataDiffBuilder.SnapshotTables(userDb);
            userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = userId, MaterialId = 1, Count = 99 });
            userDb.EntityIUserStatus.Single().Level = 50;
            store.SaveChanges(userId, before, userDb);

            Assert.Equal(userId, savePoints.RestoreSavePoint("before-test"));

            // Back as saved, in memory and after a restart, still signed in.
            foreach (UserDataStore s in new[] { store, NewStore() })
            {
                Assert.True(s.TryGet(userId, out DarkUserMemoryDatabase restored));
                Assert.Empty(restored.EntityIUserMaterial);
                Assert.Equal(1, restored.EntityIUserStatus.Single().Level);
                Assert.True(s.TryResolveSession(session.SessionKey, out long sessionUser));
                Assert.Equal(userId, sessionUser);
            }
            Assert.Equal(["before-test"], savePoints.ListSavePoints().Select(p => p.Name));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Fact]
    public void SavePoints_RejectBadNamesMissingSavesAndAmbiguousUsers()
    {
        string directory = Path.ChangeExtension(_path, null) + "-saves";
        UserDataStore store = NewStore();
        SavePoints savePoints = new(store, directory);

        Assert.Throws<ArgumentException>(() => savePoints.SaveUser(null, null));
        store.RegisterOrGetUser("device-a", new DarkMasterMemoryDatabase());
        store.RegisterOrGetUser("device-b", new DarkMasterMemoryDatabase());
        Assert.Contains("?user=", Assert.Throws<ArgumentException>(() => savePoints.SaveUser(null, null)).Message);
        Assert.Throws<ArgumentException>(() => savePoints.SaveUser("../escape", null));
        Assert.Throws<ArgumentException>(() => savePoints.RestoreSavePoint("never-saved"));
        Assert.Empty(savePoints.ListSavePoints());
    }

    [Fact]
    public void InMemoryStore_NeverEvicts()
    {
        UserDataStore store = new(_time);
        store.GetOrCreate(UserId);
        _time.Advance(TimeSpan.FromDays(1));

        Assert.Equal(0, store.EvictIdle(TimeSpan.FromMinutes(1)));
        Assert.True(store.All.ContainsKey(UserId));
    }

    [Fact]
    public void SaveChanges_WhenTheDatabaseDrifted_WritesTheWholeUser()
    {
        UserDataStore store = NewStore();
        DarkUserMemoryDatabase userDb = store.GetOrCreate(UserId);
        // In memory only: the database never got this row, so updating it fails and the store rewrites the user.
        userDb.EntityIUserMaterial.Add(new EntityIUserMaterial { UserId = UserId, MaterialId = 1, Count = 1 });
        Dictionary<string, TableSnapshot> before = UserDataDiffBuilder.SnapshotTables(userDb);
        userDb.EntityIUserMaterial[0].Count = 9;

        store.SaveChanges(UserId, before, userDb);

        EntityIUserMaterial saved = Assert.Single(_persistence.LoadUser(UserId)!.EntityIUserMaterial);
        Assert.Equal(9, saved.Count);
    }

    [Fact]
    public void Load_ImportsTheJsonSnapshotIntoTheDatabase()
    {
        UserDataStore memoryOnly = new(_time);
        (long userId, _) = memoryOnly.RegisterOrGetUser("device-json", new DarkMasterMemoryDatabase());
        string json = Path.ChangeExtension(_path, ".json");
        try
        {
            // The whole-server file the server kept before it had a user database.
            File.WriteAllText(json, System.Text.Json.JsonSerializer.Serialize(new
            {
                Users = new Dictionary<long, DarkUserMemoryDatabase> { [userId] = memoryOnly.All[userId] },
                UuidToUserId = new Dictionary<string, long> { ["device-json"] = userId },
                Sessions = Array.Empty<UserSession>(),
                SharedPrizeClaims = new Dictionary<string, int>(),
            }));
            Assert.Equal(1, NewStore().LoadUsersFromFile(json));
        }
        finally
        {
            File.Delete(json);
        }

        UserDataStore restarted = NewStore();
        Assert.Equal((userId, false), restarted.RegisterOrGetUser("device-json", new DarkMasterMemoryDatabase()));
        Assert.True(restarted.TryGet(userId, out _));
    }

    private UserServiceImpl TransferService(UserDataStore store, string userDataPath = "Data/UserData")
    {
        DarkMasterMemoryDatabase masterDb = new();
        UserDataSeeder seeder = new(Options.Create(new ServerOptions { Data = new DataOptions { UserDataPath = userDataPath } }));
        return new UserServiceImpl(store, seeder, masterDb, new MissionTracker(masterDb, new MissionCatalog(masterDb, MissionFilterTable.Empty)), _time);
    }

    [Fact]
    public async Task TransferUser_LoadsTheRealSave_SignsIntoIt_AndItSurvivesARestart()
    {
        DarkUserMemoryDatabase save = new UserDataSeeder(Options.Create(new ServerOptions { Data = new DataOptions { UserDataPath = "Data/UserData" } })).LoadFromFiles();
        long saveUserId = save.EntityIUser.Single().UserId;

        UserDataStore store = NewStore();
        TransferUserResponse transfer = await TransferService(store).TransferUser(new TransferUserRequest { Uuid = "transfer-device" }, FakeServerCallContext.Anonymous());
        AuthUserResponse auth = await TransferService(store).Auth(new AuthUserRequest { Uuid = "transfer-device", Signature = transfer.Signature }, FakeServerCallContext.Anonymous());

        Assert.Equal(saveUserId, transfer.UserId);
        Assert.Equal(saveUserId, auth.UserId);
        Assert.True(NewStore().TryGet(saveUserId, out DarkUserMemoryDatabase reloaded));
        Dictionary<string, List<string>> expected = Rows(save);
        Dictionary<string, List<string>> actual = Rows(reloaded);
        // Signing in records the device, counts the day's login and starts the quests' daily clear counts again...
        Assert.All(expected.Keys.Where(t => t is not ("SUserDevice" or "IUserLogin" or "IUserQuest" or "IUserBigHuntWeeklyStatus" or "IUserBigHuntWeeklyMaxScore")), table => Assert.True(expected[table].SequenceEqual(actual[table]), $"{table} differs"));
        // ...and starts the current Big Hunt week, which only adds rows.
        Assert.All(new[] { "IUserBigHuntWeeklyStatus", "IUserBigHuntWeeklyMaxScore" }, table => Assert.True(expected[table].All(actual[table].Contains), $"{table} lost rows"));
        Assert.Equal(save.EntityIUserQuest.Count, reloaded.EntityIUserQuest.Count);
        Dictionary<int, EntityIUserQuest> reloadedQuests = reloaded.EntityIUserQuest.ToDictionary(q => q.QuestId);
        Assert.All(save.EntityIUserQuest, quest =>
        {
            Assert.Equal(quest.ClearCount, reloadedQuests[quest.QuestId].ClearCount);
            Assert.Equal(quest.QuestStateType, reloadedQuests[quest.QuestId].QuestStateType);
            Assert.True(reloadedQuests[quest.QuestId].DailyClearCount <= quest.DailyClearCount);
        });
        Assert.Equal("transfer-device", Assert.Single(reloaded.EntitySUserDevice).Uuid);
        Assert.Equal(Assert.Single(save.EntityIUserLogin).TotalLoginCount + 1, Assert.Single(reloaded.EntityIUserLogin).TotalLoginCount);
    }

    [Fact]
    public async Task TransferUser_Again_ResetsTheAccountToTheSave()
    {
        UserDataStore store = NewStore();
        TransferUserResponse first = await TransferService(store).TransferUser(new TransferUserRequest { Uuid = "phone-1" }, FakeServerCallContext.Anonymous());
        DarkUserMemoryDatabase played = store.GetOrCreate(first.UserId);
        int savedLevel = played.EntityIUserStatus.Single().Level;
        played.EntityIUserStatus.Single().Level = 1;
        store.ReplaceUser(first.UserId, played);

        TransferUserResponse second = await TransferService(store).TransferUser(new TransferUserRequest { Uuid = "phone-2" }, FakeServerCallContext.Anonymous());

        Assert.Equal(first.UserId, second.UserId);
        Assert.Equal(savedLevel, store.GetOrCreate(first.UserId).EntityIUserStatus.Single().Level);
        Assert.True(NewStore().TryGet(first.UserId, out DarkUserMemoryDatabase reloaded));
        Assert.Equal(savedLevel, reloaded.EntityIUserStatus.Single().Level);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Data/NoSuchSave")]
    public async Task TransferUser_WithoutASave_FailsAndCreatesNothing(string userDataPath)
    {
        UserDataStore store = NewStore();

        RpcException error = await Assert.ThrowsAsync<RpcException>(() => TransferService(store, userDataPath).TransferUser(new TransferUserRequest { Uuid = "transfer-device" }, FakeServerCallContext.Anonymous()));

        Assert.Equal(StatusCode.FailedPrecondition, error.StatusCode);
        Assert.Empty(_persistence.UserIds());
        Assert.Null(_persistence.FindUserIdByDevice("transfer-device"));
    }
}
