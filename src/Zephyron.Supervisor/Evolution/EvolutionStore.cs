using System.Text.Json;
using System.Text.Json.Serialization;
using Zephyron.Zapret.Evolution;

namespace Zephyron.Supervisor.Evolution;

/// <summary>
/// Сохраненное состояние эволюционной популяции на диске.
/// </summary>
public sealed class EvolutionSaveState
{
    public int Generation { get; set; }
    public string BasePreset { get; set; } = "";
    public DateTimeOffset SavedAt { get; set; }
    public List<PresetIndividual> Population { get; set; } = [];
}

/// <summary>
/// Обеспечивает персистентность популяции в JSON-файл для возобновления эволюции.
/// </summary>
public sealed class EvolutionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static string DefaultPath => Path.Combine("config", "evolution", "population.json");
    public static string DefaultCachePath => Path.Combine("config", "evolution", "genome-cache.json");

    private readonly string? _statePath;
    private readonly string? _cachePath;

    /// <param name="cachePath">Свой файл кэша геномов (тесты не пишут в config/).</param>
    /// <param name="statePath">Свой файл состояния популяции.</param>
    public EvolutionStore(string? cachePath = null, string? statePath = null)
    {
        _cachePath = cachePath;
        _statePath = statePath;
    }

    private string CacheTarget(string? path) => path ?? _cachePath ?? DefaultCachePath;
    private string StateTarget(string? path) => path ?? _statePath ?? DefaultPath;

    public sealed record GenomeCacheEntry(
        double Score,
        int Passed,
        int Total,
        long AvgLatencyMs,
        double StreamingSpeedKBps,
        Dictionary<string, bool> HostOutcomes,
        DateTimeOffset CachedAtUtc);

    public sealed class GenomeCacheFile
    {
        public string IspAsn { get; set; } = "";
        public Dictionary<string, GenomeCacheEntry> Entries { get; set; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Загружает персистентный кэш оценок геномов для указанного провайдера (ASN) с учётом TTL.
    /// </summary>
    public async Task<Dictionary<string, GenomeCacheEntry>> LoadGenomeCacheAsync(
        string ispAsn,
        TimeSpan ttl,
        string? path = null,
        CancellationToken ct = default)
    {
        var target = CacheTarget(path);
        if (!File.Exists(target))
            return new(StringComparer.Ordinal);

        try
        {
            var json = await File.ReadAllTextAsync(target, ct);
            var file = JsonSerializer.Deserialize<GenomeCacheFile>(json, JsonOptions);
            if (file is null || !string.Equals(file.IspAsn, ispAsn, StringComparison.OrdinalIgnoreCase))
                return new(StringComparer.Ordinal);

            var cutoff = DateTimeOffset.UtcNow - ttl;
            return file.Entries
                .Where(kv => kv.Value.CachedAtUtc >= cutoff)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        }
        catch
        {
            return new(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Атомарно сохраняет персистентный кэш геномов на диск (до 200 самых свежих записей).
    /// </summary>
    public async Task SaveGenomeCacheAsync(
        string ispAsn,
        IReadOnlyDictionary<string, GenomeCacheEntry> entries,
        string? path = null,
        CancellationToken ct = default)
    {
        var target = CacheTarget(path);
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        var trimmed = entries
            .OrderByDescending(kv => kv.Value.CachedAtUtc)
            .Take(200)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        var file = new GenomeCacheFile
        {
            IspAsn = ispAsn,
            Entries = trimmed
        };

        var json = JsonSerializer.Serialize(file, JsonOptions);
        var temp = target + ".tmp";
        await File.WriteAllTextAsync(temp, json, ct);
        File.Move(temp, target, overwrite: true);
    }

    /// <summary>
    /// Атомарно сохраняет текущую популяцию на диск.
    /// </summary>
    public async Task SaveAsync(
        IReadOnlyList<PresetIndividual> population,
        int generation,
        string basePresetName,
        string? path = null,
        CancellationToken ct = default)
    {
        var target = StateTarget(path);
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        var state = new EvolutionSaveState
        {
            Generation = generation,
            BasePreset = basePresetName,
            SavedAt = DateTimeOffset.Now,
            Population = population.ToList()
        };

        var json = JsonSerializer.Serialize(state, JsonOptions);
        var temp = target + ".tmp";

        await File.WriteAllTextAsync(temp, json, ct);
        File.Move(temp, target, overwrite: true);
    }

    /// <summary>
    /// Загружает сохраненную популяцию; возвращает null, если файл отсутствует или поврежден.
    /// </summary>
    public async Task<EvolutionSaveState?> LoadAsync(string? path = null, CancellationToken ct = default)
    {
        var target = StateTarget(path);
        if (!File.Exists(target))
            return null;

        try
        {
            var json = await File.ReadAllTextAsync(target, ct);
            return JsonSerializer.Deserialize<EvolutionSaveState>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
