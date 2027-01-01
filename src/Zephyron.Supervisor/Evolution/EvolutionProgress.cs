namespace Zephyron.Supervisor.Evolution;

/// <summary>
/// Данные о текущем прогрессе поколения эволюции для UI и отчётов.
/// </summary>
public sealed record EvolutionProgress
{
    public int Generation { get; init; }
    public int MaxGenerations { get; init; }
    public double BestFitness { get; init; }
    public int BestPassed { get; init; }
    public int BestTotal { get; init; }
    public long BestLatencyMs { get; init; }
    public string BestPresetName { get; init; } = "";
    public IReadOnlyDictionary<string, bool> BestHostResults { get; init; } = new Dictionary<string, bool>();
    public string Phase { get; init; } = "";
    public bool IsComplete { get; init; }
    public string? WinnerExportPath { get; init; }
    public string? SynergyReport { get; init; }
    public DpiProfile? DetectedDpiProfile { get; init; }
    public IReadOnlyList<PresetDiffEntry>? DiffEntries { get; init; }
    public Zapret.Evolution.PresetIndividual? WinnerIndividual { get; init; }
    public string? LiveOutcomeDetail { get; init; }
    public PresetQualityCertificate? Certificate { get; init; }
    public IspProfile? DetectedIsp { get; init; }

    /// <summary>Сколько оценок в этом прогоне взято из кэша геномов (в памяти или на диске).</summary>
    public int CacheHits { get; init; }

    /// <summary>Из них взято из файла прошлых прогонов (остальные — повторы внутри этого).</summary>
    public int DiskCacheHits { get; init; }

    /// <summary>Сколько рецептов осталось в пуле после отсева неисполнимых для шаблона.</summary>
    public int PoolRecipes { get; init; }

    /// <summary>Сколько образцов (<c>--blob</c>) шаблон объявил.</summary>
    public int PoolBlobs { get; init; }

    /// <summary>Что отсеяно из пула и почему — приём без модуля или образец без объявления.</summary>
    public IReadOnlyList<string> PoolRejections { get; init; } = [];
}
