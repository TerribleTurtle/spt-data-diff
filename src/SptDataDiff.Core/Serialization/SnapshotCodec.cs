using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Serialization;

public static class SnapshotCodec
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static void Save(SptSnapshot snapshot, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(outputPath);

        var fullPath = Path.GetFullPath(outputPath);
        var parentDir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        using var fs = File.Create(fullPath);
        Save(snapshot, fs);
    }

    public static void Save(SptSnapshot snapshot, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(destination);

        if (snapshot.SchemaVersion != SchemaConstants.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported snapshot schemaVersion '{snapshot.SchemaVersion}'. Expected '{SchemaConstants.CurrentSchemaVersion}'.");
        }

        using var gz = new GZipStream(destination, CompressionLevel.Optimal, leaveOpen: true);
        JsonSerializer.Serialize(gz, snapshot, SerializerOptions);
    }

    public static SptSnapshot Load(string snapshotPath)
    {
        ArgumentNullException.ThrowIfNull(snapshotPath);
        var fullPath = Path.GetFullPath(snapshotPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Snapshot file not found: '{fullPath}'.", fullPath);
        }

        using var fs = File.OpenRead(fullPath);
        return Load(fs);
    }

    public static SptSnapshot Load(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);

        using var gz = new GZipStream(source, CompressionMode.Decompress, leaveOpen: true);
        using var doc = JsonDocument.Parse(gz);
        var root = doc.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Snapshot JSON root must be an object.");
        }

        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "schemaVersion", out var verEl)
            || !verEl.TryGetInt32(out var version)
            || version != SchemaConstants.CurrentSchemaVersion)
        {
            var actual = verEl.ValueKind == JsonValueKind.Undefined ? "missing" : verEl.GetRawText();
            throw new InvalidDataException(
                $"Unsupported snapshot schemaVersion '{actual}'. Expected '{SchemaConstants.CurrentSchemaVersion}'.");
        }

        var raw = root.Deserialize<SptSnapshot>(SerializerOptions)
            ?? throw new InvalidDataException("Snapshot deserialized to null.");

        return NormalizeSnapshot(raw);
    }

    private static SptSnapshot NormalizeSnapshot(SptSnapshot raw)
    {
        var locales = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in raw.Locales)
        {
            locales[k] = v;
        }

        var items = new SortedDictionary<MongoId, ItemTemplate>();
        foreach (var (id, item) in raw.Items)
        {
            items[id] = item with { Props = LoaderJsonHelpers.CanonicalizeJsonElement(item.Props) };
        }

        var hbCats = new SortedDictionary<MongoId, HandbookCategory>(raw.Economy.HandbookCategories.ToDictionary());
        var hbItems = new SortedDictionary<MongoId, HandbookItem>(raw.Economy.HandbookItems.ToDictionary());
        var fleaPrices = new SortedDictionary<MongoId, double>(raw.Economy.FleaPrices.ToDictionary());

        var configs = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, cfg) in raw.Configs)
        {
            configs[name] = LoaderJsonHelpers.CanonicalizeJsonElement(cfg);
        }

        var locations = new SortedDictionary<string, LocationData>(StringComparer.Ordinal);
        foreach (var (mapKey, loc) in raw.Locations)
        {
            var staticLoot = new SortedDictionary<MongoId, StaticContainerPool>();
            foreach (var (cid, pool) in loc.StaticLoot)
            {
                staticLoot[cid] = pool with
                {
                    ItemsByTpl = new SortedDictionary<MongoId, StaticPoolItem>(pool.ItemsByTpl.ToDictionary()),
                };
            }

            var staticAmmo = new SortedDictionary<string, IReadOnlyDictionary<MongoId, StaticPoolItem>>(StringComparer.Ordinal);
            foreach (var (caliber, ammoPool) in loc.StaticAmmo)
            {
                staticAmmo[caliber] = new SortedDictionary<MongoId, StaticPoolItem>(ammoPool.ToDictionary());
            }

            var looseSp = new SortedDictionary<MongoId, LooseSpawnSummary>(loc.LooseLoot.Spawnpoints.ToDictionary());
            var looseForced = new SortedDictionary<MongoId, ForcedSpawnSummary>(loc.LooseLoot.SpawnpointsForced.ToDictionary());
            var containersByTpl = new SortedDictionary<MongoId, StaticContainerTplSummary>(loc.StaticContainers.ContainersByTpl.ToDictionary());

            locations[mapKey] = loc with
            {
                StaticLoot = staticLoot,
                StaticAmmo = staticAmmo,
                LooseLoot = new LooseLootSummary(looseSp, looseForced),
                StaticContainers = loc.StaticContainers with { ContainersByTpl = containersByTpl },
            };
        }

        var quests = new SortedDictionary<MongoId, QuestEntry>();
        foreach (var (qid, q) in raw.Quests)
        {
            quests[qid] = q;
        }

        var traders = new SortedDictionary<MongoId, TraderEntry>();
        foreach (var (tid, t) in raw.Traders)
        {
            var services = t.Services
                .Select(static s => s with
                {
                    ItemsToPay = new SortedDictionary<MongoId, double>(s.ItemsToPay.ToDictionary()),
                    Requirements = LoaderJsonHelpers.CanonicalizeJsonElement(s.Requirements),
                })
                .ToArray();

            traders[tid] = t with { Services = services };
        }

        return new SptSnapshot(
            SchemaVersion: raw.SchemaVersion,
            Locales: locales,
            Items: items,
            Economy: new EconomySection(hbCats, hbItems, fleaPrices),
            Configs: configs,
            Locations: locations,
            Quests: quests,
            Traders: traders);
    }
}
