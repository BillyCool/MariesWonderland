using MariesWonderland.Accounts;
using MariesWonderland.Arena;
using MariesWonderland.Data;
using MariesWonderland.Friends;
using MariesWonderland.Models.Entities;
using MariesWonderland.Summons;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using System.Reflection;
using System.Text.Json;

namespace MariesWonderland.Persistence;

/// <summary>
/// The user database: one table per user table of <see cref="DarkUserMemoryDatabase"/> (named like the client's
/// tables, e.g. <c>IUserWeapon</c>, server-only ones like <c>SUserGift</c>), keyed by the entity's
/// <c>[PrimaryKey]</c>, plus the battle log and the device, session, shared-prize and friend tables. Values that aren't plain columns (lists,
/// dictionaries of a row) are stored as JSON. Provider-neutral; each provider derives its own context so it gets
/// its own migrations.
/// </summary>
public abstract class UserDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<DeviceAccount> Devices => Set<DeviceAccount>();
    public DbSet<StoredSession> Sessions => Set<StoredSession>();
    public DbSet<SharedPrizeClaim> SharedPrizeClaims => Set<SharedPrizeClaim>();
    public DbSet<FriendLink> FriendLinks => Set<FriendLink>();
    public DbSet<FriendRequest> FriendRequests => Set<FriendRequest>();
    public DbSet<FriendCheer> FriendCheers => Set<FriendCheer>();
    public DbSet<ArenaEntry> ArenaEntries => Set<ArenaEntry>();
    public DbSet<ArenaBattle> ArenaBattles => Set<ArenaBattle>();
    public DbSet<ArenaWeek> ArenaWeeks => Set<ArenaWeek>();
    public DbSet<AccountRecord> Accounts => Set<AccountRecord>();
    public DbSet<BridgeToken> BridgeTokens => Set<BridgeToken>();
    public DbSet<ServerSetting> ServerSettings => Set<ServerSetting>();
    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();
    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();
    public DbSet<SaveImportRequest> SaveImports => Set<SaveImportRequest>();
    public DbSet<MasterDataEdit> MasterDataEdits => Set<MasterDataEdit>();
    public DbSet<GeneralPoolEntry> GeneralPoolEntries => Set<GeneralPoolEntry>();
    public DbSet<CostumeWeaponPair> CostumeWeaponPairs => Set<CostumeWeaponPair>();
    public DbSet<GachaPresetRow> GachaPresets => Set<GachaPresetRow>();
    public DbSet<GachaPresetTierRow> GachaPresetTiers => Set<GachaPresetTierRow>();
    public DbSet<GachaBannerRow> GachaBanners => Set<GachaBannerRow>();
    public DbSet<GachaBannerPhaseRow> GachaBannerPhases => Set<GachaBannerPhaseRow>();
    public DbSet<GachaBannerPhaseBonusRow> GachaBannerPhaseBonuses => Set<GachaBannerPhaseBonusRow>();
    public DbSet<GachaBannerFeaturedRow> GachaBannerFeatured => Set<GachaBannerFeaturedRow>();
    public DbSet<GachaBannerRuleRow> GachaBannerRules => Set<GachaBannerRuleRow>();

    private static readonly MethodInfo ConfigureJsonMethod = typeof(UserDbContext).GetMethod(nameof(ConfigureJson), BindingFlags.NonPublic | BindingFlags.Static)!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (UserTable table in UserTables.All)
        {
            ConfigureRowTable(modelBuilder, table.RowType, table.Name);
        }

        // The battle log only ever grows and is never part of the in-memory user: rows are added as battles end.
        ConfigureRowTable(modelBuilder, typeof(EntitySBattleDetail), "SBattleDetail");

        modelBuilder.Entity<DeviceAccount>(entity =>
        {
            entity.ToTable("Devices");
            entity.HasKey(d => d.Uuid);
            entity.HasIndex(d => d.UserId);
        });

        modelBuilder.Entity<StoredSession>(entity =>
        {
            entity.ToTable("Sessions");
            entity.HasKey(s => s.SessionKey);
            entity.HasIndex(s => s.ExpiresAt);
        });

        modelBuilder.Entity<SharedPrizeClaim>(entity =>
        {
            entity.ToTable("SharedPrizeClaims");
            entity.HasKey(c => c.PrizeKey);
        });

        // Friends belong to two players, so they're server-wide tables rather than user tables.
        modelBuilder.Entity<FriendLink>(entity =>
        {
            entity.ToTable("FriendLinks");
            entity.HasKey(l => new { l.UserId, l.FriendUserId });
            entity.HasIndex(l => l.FriendUserId);
        });

        modelBuilder.Entity<FriendRequest>(entity =>
        {
            entity.ToTable("FriendRequests");
            entity.HasKey(r => new { r.FromUserId, r.ToUserId });
            entity.HasIndex(r => r.ToUserId);
        });

        modelBuilder.Entity<FriendCheer>(entity =>
        {
            entity.ToTable("FriendCheers");
            entity.HasKey(c => new { c.FromUserId, c.ToUserId });
            entity.HasIndex(c => c.ToUserId);
        });

        // The Arena is shared by players and bots, so it's server-wide too.
        modelBuilder.Entity<ArenaEntry>(entity =>
        {
            entity.ToTable("ArenaEntries");
            entity.HasKey(e => new { e.SeasonId, e.UserId });
            ConfigureJson<List<int>>(entity, nameof(ArenaEntry.DefenseCostumeIds));
            ConfigureJson<List<int>>(entity, nameof(ArenaEntry.DefenseAttributeTypes));
            ConfigureJson<List<long>>(entity, nameof(ArenaEntry.MatchingUserIds));
        });

        modelBuilder.Entity<ArenaBattle>(entity =>
        {
            entity.ToTable("ArenaBattles");
            entity.HasKey(b => b.BattleId);
            entity.Property(b => b.BattleId).ValueGeneratedNever();
            entity.HasIndex(b => b.SeasonId);
            ConfigureJson<List<int>>(entity, nameof(ArenaBattle.AttackerCostumeIds));
            ConfigureJson<List<int>>(entity, nameof(ArenaBattle.DefenderCostumeIds));
        });

        modelBuilder.Entity<ArenaWeek>(entity =>
        {
            entity.ToTable("ArenaWeeks");
            entity.HasKey(w => new { w.UserId, w.WeekStart });
        });

        // Player-id lookups (friends, profiles) for users that aren't in memory.
        modelBuilder.Entity<EntityIUser>().HasIndex(u => u.PlayerId);

        // Accounts, transfers and the admin tool (Accounts/AccountStore).
        modelBuilder.Entity<AccountRecord>(entity =>
        {
            entity.ToTable("Accounts");
            entity.HasKey(a => a.UserId);
            entity.Property(a => a.UserId).ValueGeneratedNever();
            entity.HasIndex(a => a.TransferCodeHash);
        });

        modelBuilder.Entity<BridgeToken>(entity =>
        {
            entity.ToTable("BridgeTokens");
            entity.HasKey(t => t.Token);
            entity.HasIndex(t => t.DeviceUuid);
            entity.HasIndex(t => t.ExpiresAt);
        });

        // The gacha general pool: one row per seeded or customized costume and weapon (Summons/GeneralPoolStore).
        modelBuilder.Entity<GeneralPoolEntry>(entity =>
        {
            entity.ToTable("GeneralPoolEntries");
            entity.HasKey(e => new { e.PossessionType, e.PossessionId });
        });

        // The weapon each costume comes with (Summons/CostumeWeaponPairStore).
        modelBuilder.Entity<CostumeWeaponPair>(entity =>
        {
            entity.ToTable("CostumeWeaponPairs");
            entity.HasKey(p => p.CostumeId);
            entity.Property(p => p.CostumeId).ValueGeneratedNever();
        });

        // Gacha rate presets and banner setups (Summons/GachaBannerStore): a banner and its child rows form one aggregate.
        modelBuilder.Entity<GachaPresetRow>(entity =>
        {
            entity.ToTable("GachaPresets");
            entity.HasKey(p => p.Key);
        });
        modelBuilder.Entity<GachaPresetTierRow>(entity =>
        {
            entity.ToTable("GachaPresetTiers");
            entity.HasKey(t => new { t.PresetKey, t.Rarity, t.Kind });
        });
        modelBuilder.Entity<GachaBannerRow>(entity =>
        {
            entity.ToTable("GachaBanners");
            entity.HasKey(b => new { b.GachaId, b.Mode });
            ConfigureJson<List<string>>(entity, nameof(GachaBannerRow.ExclusiveTiers));
        });
        modelBuilder.Entity<GachaBannerPhaseRow>(entity =>
        {
            entity.ToTable("GachaBannerPhases");
            entity.HasKey(p => new { p.GachaId, p.Mode, p.Slot });
        });
        modelBuilder.Entity<GachaBannerPhaseBonusRow>(entity =>
        {
            entity.ToTable("GachaBannerPhaseBonuses");
            entity.HasKey(b => new { b.GachaId, b.Mode, b.Slot, b.SortOrder });
        });
        modelBuilder.Entity<GachaBannerFeaturedRow>(entity =>
        {
            entity.ToTable("GachaBannerFeatured");
            entity.HasKey(f => new { f.GachaId, f.Mode, f.PossessionType, f.PossessionId });
        });
        modelBuilder.Entity<GachaBannerRuleRow>(entity =>
        {
            entity.ToTable("GachaBannerRules");
            entity.HasKey(r => new { r.GachaId, r.Mode, r.SortOrder });
            ConfigureJson<List<int>>(entity, nameof(GachaBannerRuleRow.Series));
            ConfigureJson<List<int>>(entity, nameof(GachaBannerRuleRow.Characters));
            ConfigureJson<List<int>>(entity, nameof(GachaBannerRuleRow.Include));
            ConfigureJson<List<int>>(entity, nameof(GachaBannerRuleRow.Exclude));
        });
        modelBuilder.Entity<ServerSetting>(entity =>
        {
            entity.ToTable("ServerSettings");
            entity.HasKey(s => s.Key);
        });

        modelBuilder.Entity<AuditEntry>(entity =>
        {
            entity.ToTable("AuditLog");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.At);
        });

        modelBuilder.Entity<AdminUser>(entity =>
        {
            entity.ToTable("AdminUsers");
            entity.HasKey(a => a.Name);
        });

        modelBuilder.Entity<SaveImportRequest>(entity =>
        {
            entity.ToTable("SaveImports");
            entity.HasKey(r => r.Id);
            entity.HasIndex(r => r.TicketHash);
        });

        modelBuilder.Entity<MasterDataEdit>(entity =>
        {
            entity.ToTable("MasterDataEdits");
            entity.HasKey(e => e.Id);
        });
    }

    /// <summary>Maps a row type to its table, keyed by its <c>[PrimaryKey]</c>, with non-column values as JSON.</summary>
    private static void ConfigureRowTable(ModelBuilder modelBuilder, Type rowType, string name)
    {
        EntityTypeBuilder entity = modelBuilder.Entity(rowType);
        entity.ToTable(name);

        // Keys always come from the game data (user ids, uuids, master ids); the database never makes them up.
        foreach (PropertyInfo key in typeof(EntityKey<>).MakeGenericType(rowType)
            .GetProperty(nameof(EntityKey<object>.Properties))!.GetValue(null) as IReadOnlyList<PropertyInfo> ?? [])
        {
            entity.Property(key.Name).ValueGeneratedNever();
        }

        foreach (PropertyInfo prop in rowType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.CanWrite && !IsColumnType(prop.PropertyType))
            {
                ConfigureJsonMethod.MakeGenericMethod(prop.PropertyType).Invoke(null, [entity, prop.Name]);
            }
        }
    }

    /// <summary>Whether a property type maps to a plain column; anything else is stored as JSON.</summary>
    private static bool IsColumnType(Type type)
    {
        Type t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(DateTime)
            || t == typeof(DateTimeOffset) || t == typeof(TimeSpan) || t == typeof(Guid) || t == typeof(byte[]);
    }

    private static void ConfigureJson<T>(EntityTypeBuilder entity, string propertyName)
    {
        ValueConverter<T, string> converter = new(
            v => JsonSerializer.Serialize(v, JsonOptions),
            v => JsonSerializer.Deserialize<T>(v, JsonOptions)!);
        ValueComparer<T> comparer = new(
            (a, b) => JsonSerializer.Serialize(a, JsonOptions) == JsonSerializer.Serialize(b, JsonOptions),
            v => JsonSerializer.Serialize(v, JsonOptions).GetHashCode(),
            v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, JsonOptions), JsonOptions)!);

        entity.Property<T>(propertyName).HasConversion(converter, comparer);
    }

    private static readonly JsonSerializerOptions JsonOptions = new();
}

/// <summary>A device (install) id and the user it signs in as.</summary>
public sealed class DeviceAccount
{
    public string Uuid { get; set; } = "";
    public long UserId { get; set; }
}

/// <summary>A login session issued by <c>Auth</c>.</summary>
public sealed class StoredSession
{
    public string SessionKey { get; set; } = "";
    public long UserId { get; set; }
    public DateTime ExpiresAt { get; set; }
}

/// <summary>How many of a shared limited summon prize every player on the server has won ("gachaId:prizeIndex").</summary>
public sealed class SharedPrizeClaim
{
    public string PrizeKey { get; set; } = "";
    public int Claimed { get; set; }
}
