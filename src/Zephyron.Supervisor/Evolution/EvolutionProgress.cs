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

    /// <summary>Оценка базового пресета (поколение 0) — точка отсчёта прироста.</summary>
    public Zapret.Evolution.PresetIndividual? BaselineIndividual { get; init; }

    /// <summary>Победитель подтверждённо лучше базы; <c>null</c> — база не измерена, сравнивать не с чем.</summary>
    public bool? Improved { get; init; }

    /// <summary>Детали проб лучшей особи по хостам (чем кончилось словами движка).</summary>
    public IReadOnlyDictionary<string, string> BestHostDetails { get; init; } = new Dictionary<string, string>();

    /// <summary>Задержка проб лучшей особи по хостам, мс.</summary>
    public IReadOnlyDictionary<string, long> BestHostLatencies { get; init; } = new Dictionary<string, long>();

    /// <summary>Фитнес базового пресета; <c>null</c> — база ещё не измерена.</summary>
    public double? BaselineFitness { get; init; }

    /// <summary>Сколько особей в поколении — оцененных и ещё нет; для оценки остатка времени в окне.</summary>
    public int GenerationSize { get; init; }

    /// <summary>Сколько особей поколения уже оценено, считая оценки из кэша.</summary>
    public int EvaluatedInGeneration { get; init; }
}
