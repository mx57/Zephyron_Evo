using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;

namespace Zephyron.Supervisor.Evolution;

/// <summary>
/// Главный координатор и исполнительный движок генетической эволюции пресетов.
/// </summary>
public sealed class EvolutionEngine
{
    private readonly IFitnessProbe _probe;
    private readonly EvolutionStore _store;
    private readonly PresetExporter _exporter;
    private readonly IslandModel _islandModel;
    private DpiProfile? _lastDetectedDpiProfile;
    private IspProfile? _lastDetectedIsp;

    public EvolutionEngine(IFitnessProbe probe, EvolutionStore store, PresetExporter exporter)
    {
        _probe = probe;
        _store = store;
        _exporter = exporter;
        _islandModel = new IslandModel();
    }

    /// <summary>
    /// Запускает эволюцию из одного базового пресета.
    /// </summary>
    public Task<(PresetIndividual Winner, string ExportPath)> RunAsync(
        ZapretPreset basePreset,
        string zapretRoot,
        EvolutionSettings settings,
        string outputDirectory,
        IProgress<EvolutionProgress> progress,
        CancellationToken ct,
        CancellationToken softStopToken = default,
        IReadOnlyDictionary<string, string>? luaProviders = null) =>
        RunAsync([basePreset], zapretRoot, settings, outputDirectory, progress, ct, softStopToken, luaProviders);

    /// <summary>
    /// Запускает генетическую эволюцию с пулом родительских пресетов, отобранных пользователем.
    /// </summary>
    /// <param name="luaProviders">
    /// Приём → модуль Lua по разбору папки движка (<see cref="LuaModules.Providers"/>).
    /// Без него пул recipes ограничен приёмами, которые шаблон уже применяет.
    /// </param>
    public async Task<(PresetIndividual Winner, string ExportPath)> RunAsync(
        IReadOnlyList<ZapretPreset> seedPresets,
        string zapretRoot,
        EvolutionSettings settings,
        string outputDirectory,
        IProgress<EvolutionProgress> progress,
        CancellationToken ct,
        CancellationToken softStopToken = default,
        IReadOnlyDictionary<string, string>? luaProviders = null)
    {
        if (seedPresets.Count == 0)
            throw new ArgumentException("Для эволюции должен быть выбран хотя бы один родительский пресет.", nameof(seedPresets));

        var primaryPreset = seedPresets[0];
        var pool = GenePool.ForPreset(primaryPreset, seedPresets, luaProviders);
        var rng = new Random();

        if (settings.IslandModelEnabled)
        {
            // Оценки островов — оценки поколений: без скорости потока, как и в обычном цикле.
            var islandSettings = settings.WithoutThroughput();
            var winnerInd = await _islandModel.RunAsync(seedPresets, zapretRoot, islandSettings, _probe, progress, ct, luaProviders);
            return await FinalizeWinnerAsync(winnerInd, null, primaryPreset, settings, pool, outputDirectory, progress, rng, ct);
        }

        // Экспресс-определение сигнатуры DPI ТСПУ (DPI Fingerprinting) на реальной сети
        var dpiProfile = await DpiFingerprinter.ProbeProfileAsync(_probe, ct);
        _lastDetectedDpiProfile = dpiProfile;
        _lastDetectedIsp = await IspIdentifier.ResolveCurrentIspAsync(ct);
        int targetMaxGen = settings.FastSprintMode ? Math.Min(settings.MaxGenerations, 4) : settings.MaxGenerations;

        progress.Report(new EvolutionProgress
        {
            Generation = 0,
            MaxGenerations = targetMaxGen,
            Phase = $"Оператор: {_lastDetectedIsp.DisplaySummary} · DPI: {dpiProfile.IspFilterType}. Пул рецептов: {pool.KnownRecipeSteps.Count}, образцов: {pool.KnownBlobs.Count}. Засевание генофонда...",
            DetectedDpiProfile = dpiProfile,
            DetectedIsp = _lastDetectedIsp,
            PoolRecipes = pool.KnownRecipeSteps.Count,
            PoolBlobs = pool.KnownBlobs.Count,
            PoolRejections = pool.RejectedReasons
        });

        // Поколение 0: Засевание из ВСЕХ отобранных пресетов-родителей
        var population = new List<PresetIndividual>();
        foreach (var p in seedPresets)
        {
            population.Add(PresetIndividual.FromPreset(p, 0));
        }

        // Засевание популяции целевыми стратегиями под обнаруженную сигнатуру DPI —
        // только теми, которые шаблон исполнит
        var dpiSteps = dpiProfile.RecommendedSeedSteps.Where(step => pool.IsRunnable([step])).ToList();
        if (dpiSteps.Count > 0 && population.Count > 0)
        {
            var seedInd = population[0];
            var seededGenes = new Dictionary<string, PresetGene>(seedInd.Genes, StringComparer.OrdinalIgnoreCase);
            foreach (var (secName, gene) in seedInd.Genes)
            {
                if (secName.Contains("youtube", StringComparison.OrdinalIgnoreCase) ||
                    secName.Contains("discord", StringComparison.OrdinalIgnoreCase) ||
                    secName.Contains("general", StringComparison.OrdinalIgnoreCase))
                {
                    seededGenes[secName] = gene with
                    {
                        DesyncSteps = dpiSteps
                    };
                }
            }
            population.Add(new PresetIndividual
            {
                GenerationNumber = 0,
                Genes = seededGenes
            });
        }

        // Засевание популяции (Transfer learning из журнала успешных рецептов)
        SeedFromJournal(population, primaryPreset);

        // Дополняем популяцию до PopulationSize через кроссовер и мутации отобранных родителей
        int parentIdx = 0;
        int targetPopSize = settings.FastSprintMode ? Math.Min(settings.PopulationSize, 10) : settings.PopulationSize;
        while (population.Count < targetPopSize)
        {
            var parent = population[parentIdx % seedPresets.Count];
            var mutated = GeneticOperators.Mutate(parent, pool, 0, rng, 0.25, settings.TargetSectionKey);
            population.Add(mutated);
            parentIdx++;
        }

        return await RunGenerationsLoopAsync(population, 0, primaryPreset, zapretRoot, settings, pool, outputDirectory, progress, rng, ct, softStopToken);
    }

    /// <summary>
    /// Возобновляет эволюцию из сохраненного состояния популяции.
    /// </summary>
    public async Task<(PresetIndividual Winner, string ExportPath)> ResumeAsync(
        ZapretPreset basePreset,
        string zapretRoot,
        EvolutionSettings settings,
        string outputDirectory,
        IProgress<EvolutionProgress> progress,
        CancellationToken ct,
        CancellationToken softStopToken = default,
        IReadOnlyDictionary<string, string>? luaProviders = null)
    {
        var saved = await _store.LoadAsync(ct: ct);
        if (saved is null || saved.Population.Count == 0)
        {
            return await RunAsync(basePreset, zapretRoot, settings, outputDirectory, progress, ct, softStopToken, luaProviders);
        }

        var pool = GenePool.ForPreset(basePreset, [basePreset], luaProviders);
        var rng = new Random();

        return await RunGenerationsLoopAsync(
            saved.Population,
            saved.Generation,
            basePreset,
            zapretRoot,
            settings,
            pool,
            outputDirectory,
            progress,
            rng,
            ct,
            softStopToken);
    }

    private async Task<(PresetIndividual Winner, string ExportPath)> RunGenerationsLoopAsync(
        List<PresetIndividual> population,
        int startGeneration,
        ZapretPreset basePreset,
        string zapretRoot,
        EvolutionSettings settings,
        GenePool pool,
        string outputDirectory,
        IProgress<EvolutionProgress> progress,
        Random rng,
        CancellationToken ct,
        CancellationToken softStopToken = default)
    {
        var semaphore = new SemaphoreSlim(1);
        var fitnessCache = new System.Collections.Concurrent.ConcurrentDictionary<string, FitnessResult>(StringComparer.Ordinal);

        // Оценки поколений — без скорости потока: пять секунд на видеохост и шум при весе 0,20
        // решали выбор между особями с равным числом хостов. Скорость меряют финалисты
        // (FinalizeWinnerAsync) — на тех же настройках, что пришли из окна.
        var generationSettings = settings.WithoutThroughput();

        // Ключ кэша — геном плюс контекст замера: шаблон (всё, что не входит в гены), хосты,
        // профиль, таймаут, канарейка и режим оценки (со скоростью или без). Прежде ключ был
        // один на геном, и оценка, скажем, восьми хостов на другом пресете уходила новому
        // замеру как готовая.
        string context = EvolutionComparison.ContextKey(basePreset, settings);
        string Key(string signature) => context + "|" + signature;

        static void Apply(PresetIndividual ind, FitnessResult result)
        {
            ind.FitnessScore = result.Score;
            ind.ProbesPassed = result.Passed;
            ind.ProbesTotal = result.Total;
            ind.AvgLatencyMs = result.AvgLatencyMs;
            ind.StreamingSpeedKBps = result.StreamingSpeedKBps;
            ind.LastHostOutcomes = result.HostResults.ToDictionary(k => k.Key, v => v.Value.Success);
            ind.LastHostDetails = result.HostResults.ToDictionary(k => k.Key, v => v.Value.Detail);
            ind.LastHostLatencies = result.HostResults.ToDictionary(k => k.Key, v => v.Value.LatencyMs);
        }

        _lastDetectedIsp ??= await IspIdentifier.ResolveCurrentIspAsync(ct);
        string ispAsn = _lastDetectedIsp.Asn ?? "AS0";
        int cacheHits = 0;
        int diskHits = 0;
        var persistedKeys = new HashSet<string>(StringComparer.Ordinal);
        if (settings.EnablePersistentCache)
        {
            var persisted = await _store.LoadGenomeCacheAsync(ispAsn, TimeSpan.FromHours(24), ct: ct);
            foreach (var (key, entry) in persisted)
            {
                persistedKeys.Add(key);
                fitnessCache[key] = new FitnessResult
                {
                    Score = entry.Score,
                    Passed = entry.Passed,
                    Total = entry.Total,
                    AvgLatencyMs = entry.AvgLatencyMs,
                    StreamingSpeedKBps = entry.StreamingSpeedKBps,
                    HostResults = entry.HostOutcomes.ToDictionary(
                        k => k.Key,
                        v => new ProbeOutcome { Success = v.Value },
                        StringComparer.OrdinalIgnoreCase)
                };
            }
        }

        PresetIndividual bestOverall = population
            .Where(i => i.HasValidFitness)
            .OrderByDescending(i => i.ProbesPassed)
            .ThenBy(i => i.AvgLatencyMs)
            .ThenByDescending(i => i.FitnessScore)
            .FirstOrDefault() ?? population[0];

        int maxGen = settings.FastSprintMode ? Math.Min(settings.MaxGenerations, 4) : settings.MaxGenerations;
        int targetPopSize = settings.FastSprintMode ? Math.Min(settings.PopulationSize, 10) : settings.PopulationSize;
        int engineFailures = 0;
        int launched = 0;
        int aborted = 0;

        // База — первый родитель поколения 0; её оценка меряется в первом поколении вместе со всеми.
        // При возобновлении сохранённая популяция базы не содержит — FinalizeWinnerAsync мерит её сам.
        PresetIndividual? baseline = startGeneration == 0 && population.Count > 0 ? population[0] : null;
        int stagnant = 0;

        for (int gen = startGeneration; gen < maxGen; gen++)
        {
            ct.ThrowIfCancellationRequested();
            if (softStopToken.IsCancellationRequested)
                break;

            progress.Report(new EvolutionProgress
            {
                Generation = gen + 1,
                MaxGenerations = maxGen,
                BestFitness = bestOverall.HasValidFitness ? bestOverall.FitnessScore : 0.0,
                Phase = $"Поколение {gen + 1}/{maxGen}: Оценка фитнеса особей...",
            });

            int evaluatedCount = 0;
            // Оценка особей текущего поколения (с кэшированием геномов и параллельными сетевыми пробами внутри процесса)
            var tasks = population.Select(async ind =>
            {
                if (ind.HasValidFitness)
                {
                    Interlocked.Increment(ref evaluatedCount);
                    return;
                }

                var key = Key(ind.GetGenomeSignature());
                if (fitnessCache.TryGetValue(key, out var cached))
                {
                    Apply(ind, cached);
                    Interlocked.Increment(ref evaluatedCount);
                    Interlocked.Increment(ref cacheHits);
                    if (persistedKeys.Contains(key))
                        Interlocked.Increment(ref diskHits);
                    return;
                }

                await semaphore.WaitAsync(ct);
                try
                {
                    if (softStopToken.IsCancellationRequested || Volatile.Read(ref aborted) == 1)
                        return;

                    if (fitnessCache.TryGetValue(key, out cached))
                    {
                        Apply(ind, cached);
                        Interlocked.Increment(ref evaluatedCount);
                        Interlocked.Increment(ref cacheHits);
                        if (persistedKeys.Contains(key))
                            Interlocked.Increment(ref diskHits);
                        return;
                    }

                    var result = await _probe.EvaluateAsync(ind, basePreset, generationSettings, ct);

                    if (result.EngineFailed)
                    {
                        // Результат о среде, а не об особи: в кэш не пишем.
                        var why = result.EngineFailure ?? "движок не поднялся";
                        var failures = Interlocked.Increment(ref engineFailures);
                        Apply(ind, result);

                        if (Interlocked.CompareExchange(ref launched, 0, 0) == 0 && failures >= 3)
                        {
                            Volatile.Write(ref aborted, 1);
                            throw new InvalidOperationException(
                                $"winws2 не поднялся ни разу ({failures} попыток): {why}. " +
                                "Эволюция остановлена — проверьте права администратора и закройте другие обходчики DPI.");
                        }

                        return;
                    }

                    Interlocked.Exchange(ref engineFailures, 0);
                    Interlocked.Increment(ref launched);
                    fitnessCache[key] = result;
                    Apply(ind, result);

                    int count = Interlocked.Increment(ref evaluatedCount);
                    var passSummary = string.Join(", ", result.HostResults.Select(h => $"{h.Key}: {(h.Value.Success ? "✔" : "✖")}"));

                    progress.Report(new EvolutionProgress
                    {
                        Generation = gen + 1,
                        MaxGenerations = maxGen,
                        BestFitness = bestOverall.HasValidFitness ? Math.Max(bestOverall.FitnessScore, ind.FitnessScore) : ind.FitnessScore,
                        BestPassed = bestOverall.HasValidFitness ? Math.Max(bestOverall.ProbesPassed, ind.ProbesPassed) : ind.ProbesPassed,
                        BestTotal = result.Total,
                        BestLatencyMs = bestOverall.HasValidFitness ? bestOverall.AvgLatencyMs : ind.AvgLatencyMs,
                        BestHostResults = ind.LastHostOutcomes,
                        GenerationSize = population.Count,
                        EvaluatedInGeneration = count,
                        Phase = $"Поколение {gen + 1}/{maxGen}: особь {count}/{population.Count} (пробито {result.Passed}/{result.Total} хостов, {ind.AvgLatencyMs}мс)",
                        LiveOutcomeDetail = $"[Пок. {gen + 1} | Особь {count}/{population.Count}] Пробито {result.Passed}/{result.Total} хостов ({passSummary}), пинг {result.AvgLatencyMs}мс, фитнес {result.Score:P0}"
                    });
                }
                finally
                {
                    semaphore.Release();
                }
            });

            await Task.WhenAll(tasks);

            // Лучшая из поколения — по тому же правилу, что и сравнение с рекордом.
            PresetIndividual? genBest = null;
            foreach (var candidate in population.Where(i => i.HasValidFitness))
            {
                if (genBest is null || EvolutionComparison.IsBetter(candidate, genBest))
                    genBest = candidate;
            }

            // Гарантия против деградации: особь принимается, только если она лучше —
            // с запасом на шум замера (см. EvolutionComparison).
            var recordHolder = bestOverall;
            if (genBest is not null && (!bestOverall.HasValidFitness || EvolutionComparison.IsBetter(genBest, bestOverall)))
                bestOverall = genBest;

            stagnant = ReferenceEquals(recordHolder, bestOverall) ? stagnant + 1 : 0;

            // Промежуточный отчёт
            progress.Report(new EvolutionProgress
            {
                Generation = gen + 1,
                MaxGenerations = maxGen,
                BestFitness = bestOverall.HasValidFitness ? bestOverall.FitnessScore : 0.0,
                BestPassed = bestOverall.ProbesPassed,
                BestTotal = bestOverall.ProbesTotal,
                BestLatencyMs = bestOverall.AvgLatencyMs,
                BestHostResults = bestOverall.LastHostOutcomes,
                BestPresetName = basePreset.Name,
                Phase = $"Поколение {gen + 1}/{maxGen}: Селекция и эволюционный отбор" + (cacheHits > 0 ? $" (оценок из кэша: {cacheHits})" : ""),
                CacheHits = cacheHits,
                DiskCacheHits = diskHits,
                GenerationSize = population.Count,
                EvaluatedInGeneration = population.Count,
                BaselineIndividual = baseline,
                BaselineFitness = baseline is { HasValidFitness: true } ? baseline.FitnessScore : null,
                BestHostDetails = bestOverall.LastHostDetails,
                BestHostLatencies = bestOverall.LastHostLatencies,
            });

            // Сохраняем состояние на диск и персистентный кэш геномов
            await _store.SaveAsync(population, gen + 1, basePreset.Name, ct: ct);
            if (settings.EnablePersistentCache && !fitnessCache.IsEmpty)
            {
                var now = DateTimeOffset.UtcNow;
                // На диск — только настоящие замеры: «движок не поднялся» говорит о среде,
                // и на сутки запоминать это нечего.
                var cacheEntries = fitnessCache
                    .Where(kv => !kv.Value.EngineFailed)
                    .ToDictionary(
                    k => k.Key,
                    v => new EvolutionStore.GenomeCacheEntry(
                        v.Value.Score,
                        v.Value.Passed,
                        v.Value.Total,
                        v.Value.AvgLatencyMs,
                        v.Value.StreamingSpeedKBps,
                        v.Value.HostResults.ToDictionary(h => h.Key, h => h.Value.Success, StringComparer.OrdinalIgnoreCase),
                        now),
                    StringComparer.Ordinal);
                await _store.SaveGenomeCacheAsync(ispAsn, cacheEntries, ct: ct);
            }

            // Критерий останова: достижение целевой приспособленности, мягкая остановка пользователем
            // или стагнация — столько поколений подряд рекорд не рос.
            if (softStopToken.IsCancellationRequested || (bestOverall.HasValidFitness && bestOverall.FitnessScore >= settings.ConvergeThreshold))
                break;

            if (settings.StagnationLimit > 0 && stagnant >= settings.StagnationLimit && bestOverall.HasValidFitness)
            {
                progress.Report(new EvolutionProgress
                {
                    Generation = gen + 1,
                    MaxGenerations = maxGen,
                    BestFitness = bestOverall.FitnessScore,
                    BestPassed = bestOverall.ProbesPassed,
                    BestTotal = bestOverall.ProbesTotal,
                    BestLatencyMs = bestOverall.AvgLatencyMs,
                    BestHostResults = bestOverall.LastHostOutcomes,
                    BestHostDetails = bestOverall.LastHostDetails,
                BestHostLatencies = bestOverall.LastHostLatencies,
                    BestPresetName = basePreset.Name,
                    BaselineIndividual = baseline,
                    BaselineFitness = baseline is { HasValidFitness: true } ? baseline.FitnessScore : null,
                    Phase = $"Поколение {gen + 1}/{maxGen}: рекорд не растёт уже {stagnant} поколений — дальнейший поиск бессмыслен, останавливаемся."
                });
                break;
            }

            // Формирование следующего поколения:
            // bestOverall ВСЕГДА гарантированно сохраняется в элите нового поколения (Golden Seed)
            var nextGeneration = new List<PresetIndividual> { bestOverall };
            var remainingElite = GeneticOperators.Elite(population, Math.Max(1, settings.EliteCount - 1));
            foreach (var el in remainingElite)
            {
                if (nextGeneration.Count < settings.EliteCount && el.Id != bestOverall.Id)
                    nextGeneration.Add(el);
            }

            // Адаптивная вероятность мутации в случае стагнации
            double currentMutationRate = GeneticOperators.AdaptiveMutationRate(population, settings.MutationRate);

            while (nextGeneration.Count < targetPopSize)
            {
                var p1 = GeneticOperators.TournamentSelect(population, rng, settings.TournamentSize);
                var p2 = GeneticOperators.TournamentSelect(population, rng, settings.TournamentSize);

                var (child1, child2) = GeneticOperators.Crossover(p1, p2, gen + 1, rng, settings.CrossoverRate, settings.TargetSectionKey);

                nextGeneration.Add(GeneticOperators.Mutate(child1, pool, gen + 1, rng, currentMutationRate, settings.TargetSectionKey));

                if (nextGeneration.Count < targetPopSize)
                {
                    nextGeneration.Add(GeneticOperators.Mutate(child2, pool, gen + 1, rng, currentMutationRate, settings.TargetSectionKey));
                }
            }

            GeneticOperators.EnsureDiversity(nextGeneration, bestOverall, pool, gen + 1, rng, settings.TargetSectionKey);
            population = nextGeneration;
        }

        return await FinalizeWinnerAsync(bestOverall, baseline, basePreset, settings, pool, outputDirectory, progress, rng, ct);
    }

    private async Task<(PresetIndividual Winner, string ExportPath)> FinalizeWinnerAsync(
        PresetIndividual bestOverall,
        PresetIndividual? baseline,
        ZapretPreset basePreset,
        EvolutionSettings settings,
        GenePool pool,
        string outputDirectory,
        IProgress<EvolutionProgress> progress,
        Random rng,
        CancellationToken ct)
    {
        var winner = bestOverall;

        // 0. Победитель приходит с оценкой поколения — без скорости потока. Всё, что дальше
        //    (доводка, сверка с базой, сертификация), меряется со скоростью, и сравнивать
        //    победителя с кандидатами доводки на разных шкалах нельзя: меряем его тем же
        //    способом, каким меряются финалисты. Этот замер — первый из двух при сверке.
        progress.Report(new EvolutionProgress
        {
            Generation = settings.MaxGenerations,
            MaxGenerations = settings.MaxGenerations,
            BestFitness = winner.FitnessScore,
            BestPassed = winner.ProbesPassed,
            BestTotal = winner.ProbesTotal,
            BestLatencyMs = winner.AvgLatencyMs,
            BestHostResults = winner.LastHostOutcomes,
            BestPresetName = basePreset.Name,
            Phase = "Замер победителя со скоростью потока — первый из двух..."
        });

        // Движок не поднялся — оценка поколения остаётся; сверка с базой скажет о сбое сама.
        bool winnerMeasured = await MeasureAsync(winner, basePreset, settings, ct) is not null;

        // 1. Мететический локальный поиск (Hill-Climbing fine-tuning)
        if (settings.EnableMemeticFineTuning && winnerMeasured)
        {
            progress.Report(new EvolutionProgress
            {
                Generation = settings.MaxGenerations,
                MaxGenerations = settings.MaxGenerations,
                BestFitness = winner.FitnessScore,
                BestPassed = winner.ProbesPassed,
                BestTotal = winner.ProbesTotal,
                BestLatencyMs = winner.AvgLatencyMs,
                BestHostResults = winner.LastHostOutcomes,
                BestPresetName = basePreset.Name,
                Phase = "Мететическая доводка: локальный поиск оптимальных параметров..."
            });

            var variations = GeneticOperators.GenerateLocalVariations(winner, pool, rng, count: 3);
            foreach (var candidate in variations)
            {
                ct.ThrowIfCancellationRequested();

                // Тот же способ замера, что у победителя: со скоростью и со всеми полями пробы.
                if (await MeasureAsync(candidate, basePreset, settings, ct) is null)
                    continue;

                // Максимизируем проходимость, затем фитнес и пинг — с запасом на шум замера
                if (EvolutionComparison.IsBetter(candidate, winner))
                {
                    winner = candidate;
                }
            }
        }

        // 2. Сверка с базой: победитель обязан быть подтверждённо лучше пресета, с которого начали.
        //    Одна пара замеров — шум (скорость и пинг гуляют), поэтому победитель и база мерятся
        //    дважды — и все четыре замера со скоростью, — а сравниваются средние; не лучше —
        //    так и говорим, и файл «Evolved» не создаём.
        var comparison = await CompareWithBaselineAsync(winner, baseline, winnerMeasured, basePreset, settings, progress, ct);
        bool? improved = comparison?.Improved;

        // Отчёт, сертификат и экспорт — по двум замерам со скоростью: оценка поколения
        // (без скорости) в итоговой карточке уступала бы место той же шкале, что у базы.
        if (comparison is { Improved: true })
            winner = comparison.Winner;

        if (comparison is { Improved: false })
        {
            var kept = comparison.Baseline;
            progress.Report(new EvolutionProgress
            {
                Generation = settings.MaxGenerations,
                MaxGenerations = settings.MaxGenerations,
                BestFitness = kept.FitnessScore,
                BestPassed = kept.ProbesPassed,
                BestTotal = kept.ProbesTotal,
                BestLatencyMs = kept.AvgLatencyMs,
                BestHostResults = kept.LastHostOutcomes,
                BestHostDetails = kept.LastHostDetails,
                BestHostLatencies = kept.LastHostLatencies,
                BestPresetName = basePreset.Name,
                BaselineIndividual = kept,
                BaselineFitness = kept.FitnessScore,
                Improved = false,
                Phase = comparison.Verdict,
                IsComplete = true,
                WinnerExportPath = basePreset.FilePath,
                WinnerIndividual = kept,
                DiffEntries = [],
                DetectedIsp = _lastDetectedIsp,
                DetectedDpiProfile = _lastDetectedDpiProfile
            });

            return (kept, basePreset.FilePath);
        }

        var finalBaseline = comparison?.Baseline ?? baseline;

        // 2. Комплексная проверка связки сервисов (Cross-Service Synergy Verification)
        string? synergyReport = null;
        if (settings.EnableSynergyVerification)
        {
            progress.Report(new EvolutionProgress
            {
                Generation = settings.MaxGenerations,
                MaxGenerations = settings.MaxGenerations,
                BestFitness = winner.FitnessScore,
                BestPassed = winner.ProbesPassed,
                BestTotal = winner.ProbesTotal,
                BestLatencyMs = winner.AvgLatencyMs,
                BestHostResults = winner.LastHostOutcomes,
                BestHostDetails = winner.LastHostDetails,
                BestHostLatencies = winner.LastHostLatencies,
                BestPresetName = basePreset.Name,
                BaselineIndividual = finalBaseline,
                BaselineFitness = finalBaseline is { HasValidFitness: true } ? finalBaseline.FitnessScore : null,
                Improved = improved,
                Phase = "Проверка стратегии в связке сервисов (YouTube + Discord + Twitch)..."
            });

            var syn = await _probe.VerifySynergyAsync(winner, basePreset, settings, ct);
            synergyReport = $"{syn.Verdict} (Связка: {syn.PassedCount}/{syn.TotalCount}, надёжность: {syn.SynergyScore:P0})";
        }

        // 3. Геномная редукция (Pruning) — удаление дублирующихся шагов и избыточных мутаций
        winner = GenomicPruner.Prune(winner);

        // 4. Финализирующий аудит и сертификация качества пресета
        progress.Report(new EvolutionProgress
        {
            Generation = settings.MaxGenerations,
            MaxGenerations = settings.MaxGenerations,
            BestFitness = winner.FitnessScore,
            BestPassed = winner.ProbesPassed,
            BestTotal = winner.ProbesTotal,
            BestLatencyMs = winner.AvgLatencyMs,
            BestHostResults = winner.LastHostOutcomes,
            BestHostDetails = winner.LastHostDetails,
            BestPresetName = basePreset.Name,
            BaselineIndividual = finalBaseline,
            BaselineFitness = finalBaseline is { HasValidFitness: true } ? finalBaseline.FitnessScore : null,
            Improved = improved,
            Phase = "Сертификация качества: стресс-тест в 3 раундах и проверка winws2 --dry-run..."
        });

        var certifier = new PresetQualityCertifier(_probe, _probe.ZapretRoot, _probe.WinwsPath);
        var certificate = await certifier.CertifyAsync(winner, basePreset, settings, ct);

        // 5. Построение отчёта об изменениях («Было / Стало»)
        var diffEntries = PresetDiffInspector.Inspect(basePreset, winner);

        // 6. Экспортируем финального победителя с сертификатом качества, провайдером и DPI-профилем
        _lastDetectedIsp ??= await IspIdentifier.ResolveCurrentIspAsync(ct);
        var exportPath = _exporter.Export(winner, basePreset, outputDirectory, certificate, _lastDetectedIsp, _lastDetectedDpiProfile);

        progress.Report(new EvolutionProgress
        {
            Generation = settings.MaxGenerations,
            MaxGenerations = settings.MaxGenerations,
            BestFitness = winner.FitnessScore,
            BestPassed = winner.ProbesPassed,
            BestTotal = winner.ProbesTotal,
            BestLatencyMs = winner.AvgLatencyMs,
            BestHostResults = winner.LastHostOutcomes,
            BestPresetName = basePreset.Name,
            Phase = "Эволюция завершена!",
            IsComplete = true,
            WinnerExportPath = exportPath,
            SynergyReport = synergyReport,
            DiffEntries = diffEntries,
            WinnerIndividual = winner,
            Certificate = certificate,
            BestHostDetails = winner.LastHostDetails,
            BestHostLatencies = winner.LastHostLatencies,
            BaselineIndividual = finalBaseline,
            BaselineFitness = finalBaseline is { HasValidFitness: true } ? finalBaseline.FitnessScore : null,
            Improved = improved,
            DetectedIsp = _lastDetectedIsp,
            DetectedDpiProfile = _lastDetectedDpiProfile
        });

        return (winner, exportPath);
    }

    private sealed record BaselineComparison(bool Improved, PresetIndividual Baseline, PresetIndividual Winner, string Verdict);

    /// <summary>
    /// Победитель против базового пресета, по двум замерам каждого — и оба со скоростью
    /// потока: оценку поколения (без скорости) с финальной сравнивать нельзя.
    /// </summary>
    /// <returns><c>null</c> — базу или победителя измерить не удалось (движок не поднялся), сравнивать не с чем.</returns>
    private async Task<BaselineComparison?> CompareWithBaselineAsync(
        PresetIndividual winner,
        PresetIndividual? baseline,
        bool winnerMeasured,
        ZapretPreset basePreset,
        EvolutionSettings settings,
        IProgress<EvolutionProgress> progress,
        CancellationToken ct)
    {
        // При возобновлении сохранённая популяция базы не содержит — берём пресет как он есть.
        baseline ??= PresetIndividual.FromPreset(basePreset);

        bool sameGenome = baseline.GetGenomeSignature() == winner.GetGenomeSignature();

        // Нечего подтверждать: победитель и есть база. Показываем базу самим победителем —
        // геном тот же, а оценка со скоростью, как у всех финалистов (не измерился —
        // оценка поколения, другой такой же нет).
        if (sameGenome)
        {
            return new BaselineComparison(
                false,
                winner,
                winner,
                winner.ProbesPassed == 0 && winner.ProbesTotal > 0
                    ? "Улучшений не найдено: ни базовый пресет, ни его мутанты не открыли ни одного целевого сайта. Проверьте, что выбранные сайты заблокированы без обхода, и что движок запускается."
                    : "Улучшений не найдено: базовый пресет уже лучшее, что нашлось на этой сети. Файл «Evolved» не создавался — применять нечего.");
        }

        // Второй замер победителя и два замера базы — все со скоростью. Среднее двух гасит
        // шум одного; оценка базы из поколения 0 в среднем не участвует: она без скорости.
        // Первый замер победителя уже сделан перед доводкой; не сделан (движок не поднялся) —
        // делается здесь, чтобы оба его замера были одной шкалы.
        var winnerFirst = winnerMeasured ? null : PresetIndividual.FromGenome(winner);
        var winnerSecond = PresetIndividual.FromGenome(winner);
        var baselineFirst = PresetIndividual.FromGenome(baseline);
        var baselineSecond = PresetIndividual.FromGenome(baseline);

        var measured = await Task.WhenAll(new[]
        {
            winnerFirst is null ? Task.FromResult<FitnessResult?>(new FitnessResult()) : MeasureAsync(winnerFirst, basePreset, settings, ct),
            MeasureAsync(winnerSecond, basePreset, settings, ct),
            MeasureAsync(baselineFirst, basePreset, settings, ct),
            MeasureAsync(baselineSecond, basePreset, settings, ct)
        });

        if (measured.Any(r => r is null || r.EngineFailed))
            return null;

        var winnerAverage = PresetIndividual.Averaged(winnerFirst ?? winner, winnerSecond);
        var baselineAverage = PresetIndividual.Averaged(baselineFirst, baselineSecond);

        bool better = EvolutionComparison.IsBetter(winnerAverage, baselineAverage);

        string verdict = better
            ? $"Победитель подтверждён вторым замером: {winnerAverage.ProbesPassed}/{winnerAverage.ProbesTotal} хостов, фитнес {winnerAverage.FitnessScore:P0} против {baselineAverage.ProbesPassed}/{baselineAverage.ProbesTotal} и {baselineAverage.FitnessScore:P0} у базы."
            : winnerAverage.ProbesPassed == 0 && baselineAverage.ProbesPassed == 0
                ? "Улучшений не найдено: ни базовый пресет, ни его мутанты не открыли ни одного целевого сайта. Проверьте, что выбранные сайты заблокированы без обхода, и что движок запускается."
                : "Второй замер не подтвердил превосходства: разница с базой в пределах шума. Файл «Evolved» не создавался — применять нечего.";

        progress.Report(new EvolutionProgress
        {
            Phase = verdict,
            BestPresetName = basePreset.Name,
            BaselineIndividual = baselineAverage,
            BaselineFitness = baselineAverage.FitnessScore,
            BestFitness = winnerAverage.FitnessScore,
            BestPassed = winnerAverage.ProbesPassed,
            BestTotal = winnerAverage.ProbesTotal,
            BestLatencyMs = winnerAverage.AvgLatencyMs,
            BestHostResults = winnerAverage.LastHostOutcomes,
            BestHostDetails = winnerAverage.LastHostDetails,
            BestHostLatencies = winnerAverage.LastHostLatencies,
        });

        return new BaselineComparison(better, baselineAverage, winnerAverage, verdict);
    }

    private async Task<FitnessResult?> MeasureAsync(PresetIndividual individual, ZapretPreset preset, EvolutionSettings settings, CancellationToken ct)
    {
        var result = await _probe.EvaluateAsync(individual, preset, settings, ct);

        if (result.EngineFailed)
            return null;

        individual.FitnessScore = result.Score;
        individual.ProbesPassed = result.Passed;
        individual.ProbesTotal = result.Total;
        individual.AvgLatencyMs = result.AvgLatencyMs;
        individual.StreamingSpeedKBps = result.StreamingSpeedKBps;
        individual.LastHostOutcomes = result.HostResults.ToDictionary(k => k.Key, v => v.Value.Success);
        individual.LastHostDetails = result.HostResults.ToDictionary(k => k.Key, v => v.Value.Detail);
        individual.LastHostLatencies = result.HostResults.ToDictionary(k => k.Key, v => v.Value.LatencyMs);
        return result;
    }

    private static void SeedFromJournal(List<PresetIndividual> population, ZapretPreset basePreset)
    {
        try
        {
            var journal = AutoPickJournal.Load();
            var successfulRuns = journal.Where(j => j.Entries.Any(e => e.Wrote?.Recipe is not null)).ToList();
            if (successfulRuns.Count == 0)
                return;

            var baseInd = population[0];
            var seededGenes = new Dictionary<string, PresetGene>(baseInd.Genes);

            foreach (var run in successfulRuns.Take(3))
            {
                foreach (var entry in run.Entries)
                {
                    if (entry.Wrote?.Recipe is { Length: > 0 } recipeName)
                    {
                        var recipe = DesyncRecipes.Find(basePreset, recipeName);
                        if (recipe != null)
                        {
                            foreach (var usedBy in recipe.UsedBy)
                            {
                                if (seededGenes.TryGetValue(usedBy, out var currentGene))
                                {
                                    seededGenes[usedBy] = currentGene with
                                    {
                                        DesyncSteps = recipe.Steps
                                    };
                                }
                            }
                        }
                    }
                }
            }

            population.Add(new PresetIndividual
            {
                GenerationNumber = 0,
                Genes = seededGenes
            });
        }
        catch
        {
            // Журнал опционален — сбой чтения не мешает запуску
        }
    }
}
