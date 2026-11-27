using System.Text.Json;
using System.Text.Json.Serialization;
using MariesWonderland.Models.Entities;
using MariesWonderland.Models.Type;
using MariesWonderland.Persistence;

namespace MariesWonderland.Omikuji;

/// <summary>An event's draw rule and fortunes, as the draw reads them.</summary>
public sealed record OmikujiEvent(int OmikujiId, int GuaranteedMamaDraw, IReadOnlyList<EntitySOmikujiFortune> Fortunes);

/// <summary>The live fortune draw events. Immutable and replaced as a whole.</summary>
public sealed class OmikujiTable
{
    private volatile IReadOnlyDictionary<int, OmikujiEvent> _events = new Dictionary<int, OmikujiEvent>();

    public OmikujiTable()
    {
    }

    public OmikujiTable(IEnumerable<EntitySOmikuji> events, IEnumerable<EntitySOmikujiFortune> fortunes)
    {
        ReplaceEvents(events, fortunes);
    }

    public IReadOnlyDictionary<int, OmikujiEvent> Events => _events;

    public OmikujiEvent? FindEvent(int omikujiId) => _events.GetValueOrDefault(omikujiId);

    /// <summary>Replaces the events. An event without fortunes is left out.</summary>
    public void ReplaceEvents(IEnumerable<EntitySOmikuji> events, IEnumerable<EntitySOmikujiFortune> fortunes)
    {
        ILookup<int, EntitySOmikujiFortune> byEvent = fortunes.ToLookup(f => f.OmikujiId);
        _events = events
            .Where(e => byEvent[e.OmikujiId].Any())
            .ToDictionary(e => e.OmikujiId, e => new OmikujiEvent(e.OmikujiId, e.GuaranteedMamaDraw, [.. byEvent[e.OmikujiId].OrderBy(f => f.ResultAssetId)]));
    }
}

/// <summary>
/// The fortune draw events in the database (tables <c>SOmikuji</c> and <c>SOmikujiFortune</c>). The seed
/// (<c>Data/Custom/Omikuji.json</c>) adds the events and fortunes that have no row and never changes a row.
/// </summary>
public sealed class OmikujiStore(Func<UserDbContext> createContext, OmikujiTable table, ILogger<OmikujiStore> logger)
{
    public static readonly string DefaultSeedPath = Path.Combine(AppContext.BaseDirectory, "Data", "Custom", "Omikuji.json");

    private static readonly JsonSerializerOptions SeedOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Lock _lock = new();

    public OmikujiTable Table => table;

    /// <summary>Reads the seed, inserts the events and fortunes that have no row and reloads the live table.</summary>
    public void SeedFromFile(string path)
    {
        lock (_lock)
        {
            (List<EntitySOmikuji> events, List<EntitySOmikujiFortune> fortunes) = ReadSeed(path);
            using UserDbContext db = createContext();
            HashSet<int> existingEvents = [.. db.Omikuji.Select(e => e.OmikujiId)];
            HashSet<(int, int)> existingFortunes = [.. db.OmikujiFortunes.Select(f => new { f.OmikujiId, f.ResultAssetId }).AsEnumerable().Select(f => (f.OmikujiId, f.ResultAssetId))];
            List<EntitySOmikuji> newEvents = [.. events.Where(e => !existingEvents.Contains(e.OmikujiId))];
            List<EntitySOmikujiFortune> newFortunes = [.. fortunes.Where(f => !existingFortunes.Contains((f.OmikujiId, f.ResultAssetId)))];
            db.Omikuji.AddRange(newEvents);
            db.OmikujiFortunes.AddRange(newFortunes);
            db.SaveChanges();
            logger.LogInformation("Omikuji {Path}: {Events} events and {Fortunes} fortunes added", path, newEvents.Count, newFortunes.Count);
            ReloadFromDatabase();
        }
    }

    public void ReloadFromDatabase()
    {
        lock (_lock)
        {
            using UserDbContext db = createContext();
            table.ReplaceEvents([.. db.Omikuji], [.. db.OmikujiFortunes]);
        }
    }

    /// <summary>The events and fortunes of a seed file.</summary>
    public static (List<EntitySOmikuji> Events, List<EntitySOmikujiFortune> Fortunes) ReadSeed(string path)
    {
        if (!File.Exists(path))
        {
            return ([], []);
        }

        SeedFile? file = JsonSerializer.Deserialize<SeedFile>(File.ReadAllText(path), SeedOptions);
        List<SeedEvent> seedEvents = file?.Events ?? [];
        List<EntitySOmikuji> events = [.. seedEvents.Select(e => new EntitySOmikuji { OmikujiId = e.OmikujiId, GuaranteedMamaDraw = e.GuaranteedMamaDraw })];
        List<EntitySOmikujiFortune> fortunes = [.. seedEvents.SelectMany(e => (e.Fortunes ?? []).Select(f => new EntitySOmikujiFortune
        {
            OmikujiId = e.OmikujiId,
            ResultAssetId = f.ResultAssetId,
            Name = f.Name ?? "",
            Weight = f.Weight,
            IsMama = f.IsMama,
            Rewards = [.. (f.Rewards ?? []).Select(r => new OmikujiReward { PossessionType = r.Type, PossessionId = r.Id, Count = r.Count })]
        }))];
        return (events, fortunes);
    }

    private sealed record SeedFile(List<SeedEvent>? Events);

    private sealed record SeedEvent(int OmikujiId, int GuaranteedMamaDraw, List<SeedFortune>? Fortunes);

    private sealed record SeedFortune(int ResultAssetId, string? Name, int Weight, bool IsMama, List<SeedReward>? Rewards);

    private sealed record SeedReward(PossessionType Type, int Id, int Count);
}
