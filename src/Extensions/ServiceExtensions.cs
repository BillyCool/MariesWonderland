using MariesWonderland.Configuration;
using MariesWonderland.Data;
using MariesWonderland.Missions;
using MariesWonderland.Omikuji;
using MariesWonderland.Persistence;
using MariesWonderland.Quests;
using MariesWonderland.Summons;

namespace MariesWonderland.Extensions;

/// <summary>
/// Dependency injection setup for server configuration and data stores.
/// </summary>
public static class ServiceExtensions
{
    /// <summary>
    /// Binds the <see cref="ServerOptions"/> configuration section to DI.
    /// </summary>
    public static IServiceCollection AddServerOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ServerOptions>(configuration.GetSection(ServerOptions.SectionName));
        return services;
    }

    /// <summary>
    /// Loads the master database and registers <see cref="UserDataStore"/> and related singletons.
    /// Master data and everything derived from it is resolved per request from the
    /// <see cref="MasterDataHolder"/>, so a dev-mode hot reload takes effect on the next request.
    /// </summary>
    public static IServiceCollection AddDataStores(this IServiceCollection services, IConfiguration configuration, DevModeOptions devMode)
    {
        ServerOptions options = configuration.GetSection(ServerOptions.SectionName).Get<ServerOptions>()!;

        string baseVersion = options.Data.LatestMasterDataVersion;
        string binPath = Path.Combine(options.Paths.MasterDatabase, $"{baseVersion}.bin.e");
        bool hotReload = devMode.IsMasterDataHotReloadEnabled;
        MasterDataHolder holder = new(MasterDataSnapshot.Load(binPath, baseVersion, stampFileTime: hotReload));

        ShiftableTimeProvider clock = new();
        services.AddSingleton(clock);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton(holder);
        services.AddScoped(provider => provider.GetRequiredService<MasterDataHolder>().Current);
        services.AddScoped(provider => provider.GetRequiredService<MasterDataSnapshot>().Database);
        services.AddScoped(provider => provider.GetRequiredService<MasterDataSnapshot>().GameConfig);
        services.AddScoped(provider => provider.GetRequiredService<MasterDataSnapshot>().QuestCampaigns);
        services.AddScoped(provider => provider.GetRequiredService<MasterDataSnapshot>().EnhanceCampaigns);
        services.AddScoped(provider => provider.GetRequiredService<MasterDataSnapshot>().ImportantItems);
        services.AddScoped(provider => provider.GetRequiredService<MasterDataSnapshot>().Missions);
        services.AddScoped(provider => provider.GetRequiredService<MasterDataSnapshot>().BoxSummons);
        services.AddScoped<MissionTracker>();
        services.AddScoped<QuestEngine>();
        if (hotReload)
        {
            services.AddHostedService(provider => new MasterDataReloader(
                holder, binPath, baseVersion, provider.GetRequiredService<ILogger<MasterDataReloader>>()));
        }

        string sqlitePath = DataOptions.ResolvePath(options.Data.SqliteDatabase);
        Microsoft.EntityFrameworkCore.DbContextOptions<SqliteUserDbContext> sqliteOptions = SqliteUserDbContext.OptionsFor($"Data Source={sqlitePath}");
        Func<UserDbContext> createContext = () => new SqliteUserDbContext(sqliteOptions);
        services.AddSingleton(createContext);
        services.AddSingleton(new EfUserPersistence(createContext));
        services.AddSingleton<IUserPersistence>(provider => provider.GetRequiredService<EfUserPersistence>());
        services.AddSingleton<GeneralPool>();
        services.AddSingleton<GeneralPoolStore>();
        services.AddSingleton<CostumeWeaponPairs>();
        services.AddSingleton<CostumeWeaponPairStore>();
        services.AddSingleton<GachaBanners>();
        services.AddSingleton<GachaBannerStore>();
        services.AddSingleton<OmikujiTable>();
        services.AddSingleton<OmikujiStore>();
        services.AddSingleton<GachaCatalogProvider>();
        services.AddSingleton<UserDataStore>();
        services.AddHostedService<IdleUserEvictor>();
        services.AddSingleton<UserDataSeeder>();

        return services;
    }
}
