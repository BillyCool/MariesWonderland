using MariesWonderland.Arena;
using MariesWonderland.Constants;
using MariesWonderland.Friends;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Persistence;
using System.Collections.Concurrent;
using System.Text.Json;

namespace MariesWonderland.Data;

/// <summary>
/// Manages the map of userId → <see cref="DarkUserMemoryDatabase"/>. Handles user registration and sessions.
/// Users are worked on in memory. With a <see cref="IUserPersistence"/> (the server), every change is also
/// written to the user database: requests through <see cref="SaveChanges(long, Dictionary{string, TableSnapshot}, Dictionary{string, TableSnapshot}, DarkUserMemoryDatabase)"/>,
/// new and replaced users whole. Users not in memory are loaded on first use, and idle ones can be dropped from
/// memory (<see cref="EvictIdle"/>). Without one (tests), everything stays in memory.
/// The maps are safe to use from parallel requests. A user's own database isn't: requests reach it under that
/// user's lock (<see cref="Locks"/>).
/// </summary>
public class UserDataStore(TimeProvider timeProvider, IUserPersistence? persistence = null, ILogger<UserDataStore>? logger = null)
{
    /// <summary>How long code waits for another user's lock (or a user's lock outside a request) before giving up.</summary>
    public static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<long, DarkUserMemoryDatabase> _users = new();
    private readonly ConcurrentDictionary<long, long> _lastUsedTicks = new();
    private readonly ConcurrentDictionary<string, long> _uuidToUserId = new();
    private readonly ConcurrentDictionary<string, UserSession> _sessions = new();
    private readonly ConcurrentDictionary<long, List<EntitySBattleDetail>> _battleLogs = new();

    // Users whose last write failed: their saved rows are behind memory, so the next save writes them whole.
    private readonly ConcurrentDictionary<long, byte> _unsaved = new();
    private readonly Dictionary<string, int> _sharedPrizeClaims = new(persistence?.SharedPrizeClaims() ?? new Dictionary<string, int>());
    private readonly Lock _sharedPrizeLock = new();
    private readonly Lock _registrationLock = new();
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly IUserPersistence? _persistence = persistence;
    private readonly ILogger<UserDataStore>? _logger = logger;

    /// <summary>The per-user locks requests run under.</summary>
    public UserLocks Locks { get; } = new();

    /// <summary>Friendships, friend requests and cheers (server-wide, not part of any one user).</summary>
    public FriendStore Friends { get; } = new(persistence);

    /// <summary>Arena standings, battles and weekly results (server-wide, shared by players and bots).</summary>
    public ArenaStore Arena { get; } = new(persistence);

    /// <summary>Whether changes are written to a user database.</summary>
    public bool IsPersistent => _persistence != null;

    /// <summary>How many of a shared limited prize (e.g. Mama's Dream gems) every player on the server has won so far.</summary>
    public int SharedPrizeClaimed(int gachaId, int prizeIndex)
    {
        lock (_sharedPrizeLock)
        {
            return _sharedPrizeClaims.GetValueOrDefault(SharedPrizeKey(gachaId, prizeIndex));
        }
    }

    /// <summary>Claims one of a shared limited prize; false when its <paramref name="stock"/> is already used up.</summary>
    public bool TryClaimSharedPrize(int gachaId, int prizeIndex, int stock)
    {
        lock (_sharedPrizeLock)
        {
            string key = SharedPrizeKey(gachaId, prizeIndex);
            int claimed = _sharedPrizeClaims.GetValueOrDefault(key);
            if (claimed >= stock)
            {
                return false;
            }

            _sharedPrizeClaims[key] = claimed + 1;
            _persistence?.SaveSharedPrizeClaim(key, claimed + 1);
            return true;
        }
    }

    private static string SharedPrizeKey(int gachaId, int prizeIndex) => $"{gachaId}:{prizeIndex}";

    /// <summary>
    /// Appends a finished battle to the user's battle log. The log isn't part of the in-memory user: it goes
    /// straight to the user database (or a memory-only list without one). A failed write is logged, not thrown.
    /// </summary>
    public void RecordBattle(EntitySBattleDetail detail)
    {
        if (_persistence == null)
        {
            List<EntitySBattleDetail> log = _battleLogs.GetOrAdd(detail.UserId, _ => []);
            lock (log)
            {
                log.Add(detail);
            }
            return;
        }

        try
        {
            _persistence.AddBattleDetail(detail);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Recording a battle of user {UserId} failed", detail.UserId);
        }
    }

    /// <summary>The user's battle log, oldest first.</summary>
    public IReadOnlyList<EntitySBattleDetail> BattleDetails(long userId)
    {
        if (_persistence != null)
            return _persistence.BattleDetails(userId);

        if (!_battleLogs.TryGetValue(userId, out List<EntitySBattleDetail>? log))
            return [];

        lock (log)
        {
            return [.. log];
        }
    }

    /// <summary>The battles of one quest recorded at or after <paramref name="sinceUtc"/>, oldest first.</summary>
    public IReadOnlyList<EntitySBattleDetail> BattleDetails(long userId, int questId, DateTime sinceUtc)
    {
        if (_persistence != null)
            return _persistence.BattleDetails(userId, questId, sinceUtc);

        if (!_battleLogs.TryGetValue(userId, out List<EntitySBattleDetail>? log))
            return [];

        lock (log)
        {
            return [.. log.Where(d => d.QuestId == questId && d.RecordedAt >= sinceUtc)];
        }
    }

    /// <summary>
    /// Look up or create a user by UUID. Returns the userId and whether the user is new.
    /// For new users, seeds the initial data into their database.
    /// </summary>
    public (long UserId, bool IsNew) RegisterOrGetUser(string uuid, DarkMasterMemoryDatabase masterDb)
    {
        if (TryFindDevice(uuid, out long existingId))
            return (existingId, false);

        lock (_registrationLock)
        {
            if (TryFindDevice(uuid, out existingId))
                return (existingId, false);

            long userId = NewUserId();
            DarkUserMemoryDatabase db = new() { UserId = userId };
            SeedInitialUserData(db, masterDb);
            _persistence?.ReplaceUser(db);
            _persistence?.SaveDevice(uuid, userId);
            _users[userId] = db;
            MarkUsed(userId);
            _uuidToUserId[uuid] = userId;
            return (userId, true);
        }
    }

    private bool TryFindDevice(string uuid, out long userId)
    {
        if (_uuidToUserId.TryGetValue(uuid, out userId))
            return true;

        long? saved = _persistence?.FindUserIdByDevice(uuid);
        if (saved == null)
            return false;

        userId = saved.Value;
        _uuidToUserId[uuid] = userId;
        return true;
    }

    /// <summary>
    /// Creates a new authenticated session for the user with the given TTL.
    /// </summary>
    public UserSession CreateSession(long userId, TimeSpan ttl)
    {
        DateTime now = _timeProvider.GetUtcNow().UtcDateTime;
        foreach ((string expiredKey, UserSession expired) in _sessions)
        {
            if (expired.ExpiresAt <= now)
                _sessions.TryRemove(expiredKey, out _);
        }

        string key = $"session_{userId}_{Guid.NewGuid():N}";
        UserSession session = new(key, userId, now.Add(ttl));
        _persistence?.SaveSession(session, now);
        _sessions[key] = session;
        return session;
    }

    /// <summary>
    /// Resolves a session key to a userId if the session exists and has not expired.
    /// </summary>
    public bool TryResolveSession(string sessionKey, out long userId)
    {
        if (!_sessions.TryGetValue(sessionKey, out UserSession? session))
        {
            session = _persistence?.FindSession(sessionKey);
            if (session != null)
                _sessions[sessionKey] = session;
        }

        if (session != null && session.ExpiresAt > _timeProvider.GetUtcNow().UtcDateTime)
        {
            userId = session.UserId;
            return true;
        }
        userId = 0;
        return false;
    }

    /// <summary>
    /// Returns the user's database (from memory, else the user database), creating an empty one if not found.
    /// </summary>
    public DarkUserMemoryDatabase GetOrCreate(long userId)
    {
        MarkUsed(userId);
        return _users.GetOrAdd(userId, id => _persistence?.LoadUser(id) ?? new DarkUserMemoryDatabase { UserId = id });
    }

    /// <summary>
    /// Registers a pre-seeded database under a UUID. If the UUID is already mapped,
    /// returns the existing userId without overwriting. Otherwise stores the seeded
    /// database and maps the UUID to the userId found inside it.
    /// </summary>
    public long SeedUserFromDatabase(string uuid, DarkUserMemoryDatabase seededDb)
    {
        lock (_registrationLock)
        {
            if (TryFindDevice(uuid, out long existingId))
                return existingId;

            long userId = seededDb.EntityIUser.FirstOrDefault()?.UserId ?? NewUserId();
            seededDb.UserId = userId;
            _persistence?.ReplaceUser(seededDb);
            _persistence?.SaveDevice(uuid, userId);
            _users[userId] = seededDb;
            MarkUsed(userId);
            _uuidToUserId[uuid] = userId;
            return userId;
        }
    }

    /// <summary>
    /// Attempts to retrieve a user's database (from memory, else the user database) without creating one.
    /// </summary>
    public bool TryGet(long userId, out DarkUserMemoryDatabase db)
    {
        if (!_users.TryGetValue(userId, out db!))
        {
            DarkUserMemoryDatabase? saved = _persistence?.LoadUser(userId);
            if (saved == null)
                return false;

            db = _users.GetOrAdd(userId, saved);
        }

        MarkUsed(userId);
        return true;
    }

    /// <summary>
    /// Finds the user database whose EntityIUser record matches the given playerId.
    /// Returns false if no user has that playerId.
    /// </summary>
    public bool TryGetByPlayerId(long playerId, out DarkUserMemoryDatabase db)
    {
        foreach ((long userId, DarkUserMemoryDatabase userDb) in _users)
        {
            if (userDb.EntityIUser.Any(u => u.PlayerId == playerId))
            {
                MarkUsed(userId);
                db = userDb;
                return true;
            }
        }

        long? saved = _persistence?.FindUserIdByPlayerId(playerId);
        if (saved != null && TryGet(saved.Value, out db))
            return true;

        db = null!;
        return false;
    }

    /// <summary>The user a player id belongs to, without loading them; null when no user has it.</summary>
    public long? FindUserIdByPlayerId(long playerId)
    {
        if (_persistence != null)
        {
            return _persistence.FindUserIdByPlayerId(playerId);
        }

        foreach ((long userId, DarkUserMemoryDatabase userDb) in _users)
        {
            if (userDb.EntityIUser.Any(u => u.PlayerId == playerId))
            {
                return userId;
            }
        }
        return null;
    }

    /// <summary>
    /// The cards of these users (every user when null), without loading or locking them: from the user database,
    /// which every request's changes are already written to, or from memory without one. Unknown users are left out.
    /// </summary>
    public IReadOnlyList<PlayerCard> PlayerCards(IReadOnlyCollection<long>? userIds = null)
    {
        if (_persistence != null)
        {
            return _persistence.PlayerCards(userIds);
        }

        IEnumerable<DarkUserMemoryDatabase> users = userIds == null
            ? _users.Values
            : userIds.Select(id => _users.GetValueOrDefault(id)).OfType<DarkUserMemoryDatabase>();
        return [.. users.Select(PlayerCard.From).OfType<PlayerCard>()];
    }

    /// <summary>
    /// Stores a user database, replacing any existing one for that userId (in the user database too).
    /// </summary>
    public void ReplaceUser(long userId, DarkUserMemoryDatabase db)
    {
        db.UserId = userId;
        _persistence?.ReplaceUser(db);
        _users[userId] = db;
        MarkUsed(userId);
    }

    /// <summary>The users in memory now.</summary>
    public IReadOnlyDictionary<long, DarkUserMemoryDatabase> All => _users;

    /// <summary>
    /// Writes what a request changed in the user's database, given snapshots from before and after it. Call it
    /// while holding the user's lock. If the write fails (say the saved rows had drifted), the whole user is
    /// written again. If that fails too, it's logged, the user is marked unsaved, and their next save (or their
    /// eviction from memory) writes them whole, so the changes that only made it to memory aren't lost.
    /// </summary>
    public void SaveChanges(long userId, Dictionary<string, TableSnapshot> before, Dictionary<string, TableSnapshot> after, DarkUserMemoryDatabase userDb)
    {
        if (_persistence == null)
            return;

        if (_unsaved.ContainsKey(userId))
        {
            TryReplaceUnsaved(userId, userDb);
            return;
        }

        UserChangeSet changes = UserDataDiffBuilder.BuildChangeSet(before, after);
        if (changes.IsEmpty)
            return;

        try
        {
            _persistence.SaveChanges(userId, changes);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Saving the changes of user {UserId} failed; writing the whole user instead", userId);
            _unsaved[userId] = 0;
            TryReplaceUnsaved(userId, userDb);
        }
    }

    /// <summary>Writes an unsaved user whole; true when that worked (they're saved again).</summary>
    private bool TryReplaceUnsaved(long userId, DarkUserMemoryDatabase userDb)
    {
        try
        {
            _persistence!.ReplaceUser(userDb);
            _unsaved.TryRemove(userId, out _);
            return true;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Writing user {UserId} failed; their latest changes are only in memory until a later save works", userId);
            return false;
        }
    }

    /// <summary>Like the other overload, snapshotting the user as they are now.</summary>
    public void SaveChanges(long userId, Dictionary<string, TableSnapshot> before, DarkUserMemoryDatabase userDb)
    {
        if (_persistence != null)
            SaveChanges(userId, before, UserDataDiffBuilder.SnapshotTables(userDb), userDb);
    }

    /// <summary>
    /// Drops users not used for <paramref name="idleFor"/> from memory (they're already saved). Users busy right now
    /// are skipped. Does nothing without a user database. Returns how many were dropped.
    /// </summary>
    public int EvictIdle(TimeSpan idleFor)
    {
        if (_persistence == null)
            return 0;

        long cutoff = _timeProvider.GetUtcNow().UtcTicks - idleFor.Ticks;
        int evicted = 0;
        foreach (long userId in _users.Keys)
        {
            if (_lastUsedTicks.GetValueOrDefault(userId) > cutoff)
                continue;

            using IDisposable? userLock = Locks.TryAcquire(userId, TimeSpan.Zero);
            if (userLock == null || _lastUsedTicks.GetValueOrDefault(userId) > cutoff)
                continue;

            // A user whose changes never reached the database stays in memory until they do.
            if (_unsaved.ContainsKey(userId) && (!_users.TryGetValue(userId, out DarkUserMemoryDatabase? unsavedDb) || !TryReplaceUnsaved(userId, unsavedDb)))
                continue;

            if (_users.TryRemove(userId, out _))
            {
                _lastUsedTicks.TryRemove(userId, out _);
                evicted++;
            }
        }
        return evicted;
    }

    /// <summary>
    /// Drops a user from memory without saving, so the next access loads them from the user database again (or starts
    /// them fresh when there is none). The caller must hold the user's lock.
    /// </summary>
    public void ForgetUser(long userId)
    {
        _users.TryRemove(userId, out _);
        _lastUsedTicks.TryRemove(userId, out _);
    }

    private void MarkUsed(long userId) => _lastUsedTicks[userId] = _timeProvider.GetUtcNow().UtcTicks;

    /// <summary>The ids of every user: saved ones with a user database, else the ones in memory.</summary>
    public IReadOnlyList<long> UserIds() => _persistence?.UserIds() ?? [.. _users.Keys];

    /// <summary>
    /// The user's data as JSON, a save point for <see cref="RestoreUser"/>; null when there's no such user. Taken
    /// while holding the user's lock, so no request is changing them mid-write.
    /// </summary>
    public string? ExportUser(long userId)
    {
        using IDisposable userLock = Locks.TryAcquire(userId, LockTimeout)
            ?? throw new TimeoutException($"User {userId} stayed busy.");
        return TryGet(userId, out DarkUserMemoryDatabase db) ? JsonSerializer.Serialize(db, SavePointOptions) : null;
    }

    /// <summary>
    /// Puts a user back as a save point from <see cref="ExportUser"/> has them, in memory and in the user database.
    /// Their devices and sessions stay as they are. Returns the user's id.
    /// </summary>
    public long RestoreUser(string json)
    {
        DarkUserMemoryDatabase db = JsonSerializer.Deserialize<DarkUserMemoryDatabase>(json)
            ?? throw new InvalidDataException("The save point is empty.");
        long userId = db.EntityIUser.FirstOrDefault()?.UserId ?? db.UserId;
        if (userId == 0)
            throw new InvalidDataException("The save point has no user.");

        using IDisposable userLock = Locks.TryAcquire(userId, LockTimeout)
            ?? throw new TimeoutException($"User {userId} stayed busy.");
        ReplaceUser(userId, db);
        return userId;
    }

    private static readonly JsonSerializerOptions SavePointOptions = new() { WriteIndented = true };

    /// <summary>
    /// Imports a whole-server JSON snapshot (the file the server kept before it had a user database), replacing the
    /// current in-memory state; with a user database, the file's users, devices, sessions and prize claims are
    /// written there too (users whole).
    /// Returns the number of users loaded.
    /// </summary>
    public int LoadUsersFromFile(string filePath)
    {
        if (!File.Exists(filePath))
            return 0;

        string json = File.ReadAllText(filePath);
        UserDataSnapshot? snapshot = JsonSerializer.Deserialize<UserDataSnapshot>(json);

        if (snapshot is null)
            return 0;

        _users.Clear();
        _lastUsedTicks.Clear();
        _uuidToUserId.Clear();
        _sessions.Clear();

        DateTime now = _timeProvider.GetUtcNow().UtcDateTime;
        foreach ((long userId, DarkUserMemoryDatabase db) in snapshot.Users)
        {
            db.UserId = userId;
            _persistence?.ReplaceUser(db);
            _users[userId] = db;
            MarkUsed(userId);
        }

        foreach ((string uuid, long userId) in snapshot.UuidToUserId)
        {
            _persistence?.SaveDevice(uuid, userId);
            _uuidToUserId[uuid] = userId;
        }

        foreach (UserSession session in snapshot.Sessions)
        {
            if (session.ExpiresAt > now)
                _persistence?.SaveSession(session, now);
            _sessions[session.SessionKey] = session;
        }

        lock (_sharedPrizeLock)
        {
            _sharedPrizeClaims.Clear();
            foreach ((string key, int claimed) in snapshot.SharedPrizeClaims)
            {
                _persistence?.SaveSharedPrizeClaim(key, claimed);
                _sharedPrizeClaims[key] = claimed;
            }
        }

        return _users.Count;
    }

    /// <summary>
    /// Creates a fresh account with the starting data a new install gets, but no device: it is reached by a
    /// transfer (admin invites). Returns its user id.
    /// </summary>
    public long CreateUser(DarkMasterMemoryDatabase masterDb)
    {
        lock (_registrationLock)
        {
            long userId = NewUserId();
            DarkUserMemoryDatabase db = new() { UserId = userId };
            SeedInitialUserData(db, masterDb);
            _persistence?.ReplaceUser(db);
            _users[userId] = db;
            MarkUsed(userId);
            return userId;
        }
    }

    /// <summary>
    /// Stores an imported save as a new account: a new user id written into every row, and its player id kept
    /// unless another player has it (then a new one). Returns the new user id.
    /// </summary>
    public long ImportUser(DarkUserMemoryDatabase save)
    {
        lock (_registrationLock)
        {
            long userId = NewUserId();
            foreach (UserTable table in UserTables.All)
            {
                foreach (IUserEntity row in (System.Collections.IEnumerable)table.Property.GetValue(save)!)
                {
                    row.UserId = userId;
                }
            }
            save.UserId = userId;

            EntityIUser? user = save.EntityIUser.FirstOrDefault();
            if (user != null && (user.PlayerId == 0 || FindUserIdByPlayerId(user.PlayerId) != null))
            {
                long playerId;
                do
                {
                    playerId = GeneratePlayerId();
                }
                while (FindUserIdByPlayerId(playerId) != null);
                user.PlayerId = playerId;
            }

            _persistence?.ReplaceUser(save);
            _users[userId] = save;
            MarkUsed(userId);
            return userId;
        }
    }

    /// <summary>
    /// Signs a device in as <paramref name="userId"/> from now on. With <paramref name="onlyDevice"/>, every other
    /// device and every session of the account is removed, so the old phone is signed out (a transfer).
    /// </summary>
    public void LinkDevice(string uuid, long userId, bool onlyDevice)
    {
        lock (_registrationLock)
        {
            if (onlyDevice)
            {
                RemoveDevices(userId);
                RevokeSessions(userId);
            }

            _persistence?.SaveDevice(uuid, userId);
            _uuidToUserId[uuid] = userId;
        }
    }

    /// <summary>The device ids that sign in as the user.</summary>
    public IReadOnlyList<string> DevicesOf(long userId)
    {
        if (_persistence != null)
        {
            return _persistence.DevicesOf(userId);
        }
        return [.. _uuidToUserId.Where(d => d.Value == userId).Select(d => d.Key)];
    }

    /// <summary>The user's sessions that haven't expired.</summary>
    public IReadOnlyList<UserSession> SessionsOf(long userId)
    {
        DateTime now = _timeProvider.GetUtcNow().UtcDateTime;
        IEnumerable<UserSession> sessions = _persistence?.SessionsOf(userId) ?? (IEnumerable<UserSession>)_sessions.Values.Where(s => s.UserId == userId);
        return [.. sessions.Where(s => s.ExpiresAt > now)];
    }

    /// <summary>Every session that hasn't expired.</summary>
    public IReadOnlyList<UserSession> LiveSessions()
    {
        DateTime now = _timeProvider.GetUtcNow().UtcDateTime;
        IEnumerable<UserSession> sessions = _persistence?.AllSessions() ?? (IEnumerable<UserSession>)_sessions.Values;
        return [.. sessions.Where(s => s.ExpiresAt > now)];
    }

    /// <summary>Removes every device of the user; they can't sign in until a transfer links a device again.</summary>
    public int RemoveDevices(long userId)
    {
        foreach (string uuid in _uuidToUserId.Where(d => d.Value == userId).Select(d => d.Key).ToList())
        {
            _uuidToUserId.TryRemove(uuid, out _);
        }
        return _persistence?.RemoveDevicesOf(userId) ?? 0;
    }

    /// <summary>Ends every session of the user: their next call fails as signed out and the client returns to the title.</summary>
    public int RevokeSessions(long userId)
    {
        int removed = 0;
        foreach (string key in _sessions.Where(s => s.Value.UserId == userId).Select(s => s.Key).ToList())
        {
            if (_sessions.TryRemove(key, out _))
            {
                removed++;
            }
        }
        return Math.Max(removed, _persistence?.RemoveSessionsOf(userId) ?? 0);
    }

    /// <summary>Whether a device id is known.</summary>
    public bool IsKnownDevice(string uuid) => TryFindDevice(uuid, out _);

    /// <summary>The user a device id signs in as, if known.</summary>
    public long? FindUserIdByDevice(string uuid) => TryFindDevice(uuid, out long userId) ? userId : null;

    /// <summary>A random user ID no other user has.</summary>
    private long NewUserId()
    {
        long userId;
        do
        {
            userId = GenerateUserId();
        }
        while (_users.ContainsKey(userId) || _persistence?.LoadUser(userId) != null);
        return userId;
    }

    /// <summary>
    /// Generates a random 19-digit user ID.
    /// </summary>
    private static long GenerateUserId()
    {
        // Random 19-digit positive long (range: 1e18 to 2e18)
        return Random.Shared.NextInt64(GameConstants.MinUserId, GameConstants.MaxUserId);
    }

    /// <summary>
    /// Generates a random 12-digit player ID.
    /// </summary>
    private static long GeneratePlayerId()
    {
        // Random 12-digit positive long (range: 1e11 to 1e12); the client's ID search box takes 12 digits
        return Random.Shared.NextInt64(GameConstants.MinPlayerId, GameConstants.MaxPlayerId);
    }

    /// <summary>
    /// Populates a new user database with default records (profile, status, starting weapons, etc.).
    /// </summary>
    private void SeedInitialUserData(DarkUserMemoryDatabase db, DarkMasterMemoryDatabase masterDb)
    {
        var nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        db.EntityIUser.Add(new EntityIUser
        {
            UserId = db.UserId,
            PlayerId = GeneratePlayerId(),
            OsType = 2,
            PlatformType = PlatformType.GOOGLE_PLAY_STORE,
            UserRestrictionType = 0,
            RegisterDatetime = nowMs,
            GameStartDatetime = nowMs
        });

        db.EntityIUserSetting.Add(new EntityIUserSetting
        {
            UserId = db.UserId,
            IsNotifyPurchaseAlert = false
        });

        db.EntityIUserStatus.Add(new EntityIUserStatus
        {
            UserId = db.UserId,
            Level = 1,
            Exp = 0,
            StaminaMilliValue = 60000,
            StaminaUpdateDatetime = nowMs
        });

        db.EntityIUserProfile.Add(new EntityIUserProfile
        {
            UserId = db.UserId,
            Name = string.Empty,
            NameUpdateDatetime = nowMs,
            Message = string.Empty,
            MessageUpdateDatetime = nowMs,
            FavoriteCostumeId = 0,
            FavoriteCostumeIdUpdateDatetime = nowMs
        });

        db.EntityIUserLogin.Add(new EntityIUserLogin
        {
            UserId = db.UserId,
            TotalLoginCount = 1,
            ContinualLoginCount = 1,
            MaxContinualLoginCount = 1,
            LastLoginDatetime = nowMs,
            LastComebackLoginDatetime = 0
        });

        db.EntityIUserLoginBonus.Add(new EntityIUserLoginBonus
        {
            UserId = db.UserId,
            LoginBonusId = 1,
            CurrentPageNumber = 1,
            CurrentStampNumber = 0,
            LatestRewardReceiveDatetime = 0
        });

        db.EntityIUserTutorialProgress.Add(new EntityIUserTutorialProgress
        {
            UserId = db.UserId,
            TutorialType = TutorialType.GAME_START,
            ProgressPhase = 0,
            ChoiceId = 0
        });

        // One-row-per-user tables present on every real account, seeded with default values
        db.EntityIUserGem.Add(new EntityIUserGem { UserId = db.UserId });
        db.EntityIUserExplore.Add(new EntityIUserExplore { UserId = db.UserId });
        db.EntityIUserMainQuestFlowStatus.Add(new EntityIUserMainQuestFlowStatus { UserId = db.UserId });
        db.EntityIUserMainQuestMainFlowStatus.Add(new EntityIUserMainQuestMainFlowStatus { UserId = db.UserId });
        db.EntityIUserMainQuestProgressStatus.Add(new EntityIUserMainQuestProgressStatus { UserId = db.UserId });
        db.EntityIUserMainQuestReplayFlowStatus.Add(new EntityIUserMainQuestReplayFlowStatus { UserId = db.UserId });
        db.EntityIUserEventQuestProgressStatus.Add(new EntityIUserEventQuestProgressStatus { UserId = db.UserId });
        db.EntityIUserExtraQuestProgressStatus.Add(new EntityIUserExtraQuestProgressStatus { UserId = db.UserId });
        db.EntityIUserSideStoryQuestSceneProgressStatus.Add(new EntityIUserSideStoryQuestSceneProgressStatus { UserId = db.UserId });
        db.EntityIUserPortalCageStatus.Add(new EntityIUserPortalCageStatus { UserId = db.UserId });
        db.EntityIUserBigHuntProgressStatus.Add(new EntityIUserBigHuntProgressStatus { UserId = db.UserId });
        db.EntityIUserEventQuestGuerrillaFreeOpen.Add(new EntityIUserEventQuestGuerrillaFreeOpen { UserId = db.UserId });
        db.EntityIUserEventQuestDailyGroupCompleteReward.Add(new EntityIUserEventQuestDailyGroupCompleteReward { UserId = db.UserId });
        db.EntityIUserShopReplaceable.Add(new EntityIUserShopReplaceable { UserId = db.UserId });
        // Arena battle points start full.
        int maxBattlePoints = GameConfig.From(masterDb.EntityMConfig).PvpMaxBattlePoint;
        db.EntityIUserPvpStatus.Add(new EntityIUserPvpStatus { UserId = db.UserId, StaminaMilliValue = maxBattlePoints * 1000, StaminaUpdateDatetime = nowMs });
        db.EntityIUserPvpDefenseDeck.Add(new EntityIUserPvpDefenseDeck { UserId = db.UserId });
        db.EntityIUserQuestAutoOrbit.Add(new EntityIUserQuestAutoOrbit { UserId = db.UserId });
    }
}

/// <summary>
/// The whole-server JSON snapshot the server kept before it had a user database, imported on a first start.
/// </summary>
file record UserDataSnapshot
{
    public Dictionary<long, DarkUserMemoryDatabase> Users { get; init; } = [];
    public Dictionary<string, long> UuidToUserId { get; init; } = [];
    public List<UserSession> Sessions { get; init; } = [];

    /// <summary>Server-wide claims of shared limited summon prizes, keyed "gachaId:prizeIndex".</summary>
    public Dictionary<string, int> SharedPrizeClaims { get; init; } = [];
}

