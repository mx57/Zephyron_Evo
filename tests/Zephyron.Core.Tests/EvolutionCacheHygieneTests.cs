using Zephyron.Supervisor.Evolution;
using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Кэш геномов помнит только настоящие замеры и только в том контексте, в котором их сделали.
/// Прежде неудачный запуск движка (нет прав, драйвер занят) записывался как «0» на сутки
/// для всех геномов запуска — и следующая эволюция читала нули, ничего не измеряя.
/// </summary>
public sealed class EvolutionCacheHygieneTests
{
    private static ZapretPreset Base(string name = "TestBase") => new()
    {
        Name = name,
        FilePath = name + ".txt",
        GlobalArguments = ["--wf-tcp-out=443"],
        Sections =
        [
            new ZapretSection
            {
                Name = "youtube",
                HostListPaths = [],
                InlineDomains = [],
                IpSetPaths = [],
                DesyncRecipes = ["multisplit:pos=1:seqovl=568"],
                RawArguments = ["--name=youtube", "--filter-tcp=443", "--out-range=-d8", "--lua-desync=multisplit:pos=1:seqovl=568"]
            }
        ]
    };

    private static EvolutionSettings Settings(params string[] hosts) => new()
    {
        FastSprintMode = true,
        PopulationSize = 6,
        MaxGenerations = 2,
        EnableMemeticFineTuning = false,
        EnableSynergyVerification = false,
        EnablePersistentCache = true,
        TargetHosts = hosts.ToList()
    };

    [Fact]
    public async Task Engine_ThatCannotStart_IsReportedAsEngineFailure()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-nolaunch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tempDir, "exe"));

        try
        {
            // Файл на месте, но это не исполняемый файл: движок не стартует, и это ошибка среды.
            await File.WriteAllTextAsync(Path.Combine(tempDir, "exe", "winws2.exe"), "");
            var probe = new FitnessProbe(tempDir);

            var result = await probe.EvaluateAsync(PresetIndividual.FromPreset(Base()), Base(), Settings("www.youtube.com"), CancellationToken.None);

            Assert.True(result.EngineFailed);
            Assert.False(string.IsNullOrWhiteSpace(result.EngineFailure));
            Assert.Equal(0, result.Passed);
            Assert.All(result.HostResults.Values, outcome => Assert.False(outcome.Success));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Engine_ThatNeverLaunches_AbortsInsteadOfEvolvingZeros()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-abort-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var probe = new ScriptedProbe(fail => true);
            var engine = new EvolutionEngine(probe, new EvolutionStore(), new PresetExporter());

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                engine.RunAsync([Base()], tempDir, Settings("www.youtube.com"), tempDir,
                    new Progress<EvolutionProgress>(), CancellationToken.None));

            Assert.Contains("не поднялся", error.Message);
            Assert.Equal(3, probe.Calls);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task FailedLaunch_IsNotPersisted_OtherMeasurementsAre()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var cachePath = Path.Combine(tempDir, "genome-cache.json");

        try
        {
            var preset = Base();
            var baseSignature = PresetIndividual.FromPreset(preset).GetGenomeSignature();

            // Первый вызов (это базовый геном) движок не поднялся, дальше — обычные замеры.
            var probe = new ScriptedProbe(signature => signature == baseSignature);
            var engine = new EvolutionEngine(probe, new EvolutionStore(cachePath, Path.Combine(tempDir, "population.json")), new PresetExporter());

            var (winner, _) = await engine.RunAsync([preset], tempDir, Settings("www.youtube.com"), tempDir,
                new Progress<EvolutionProgress>(), CancellationToken.None);

            Assert.True(winner.HasValidFitness);
            Assert.NotEqual(baseSignature, winner.GetGenomeSignature());

            // На диске — только настоящие замеры: геном с неудачным запуском в файл не попал.
            // Ключ в файле — «контекст|геном»: проверяем точный ключ, а не вхождение
            // (геном с добавленным шагом начинается с тех же шагов, что и базовый).
            var text = await File.ReadAllTextAsync(cachePath);
            Assert.DoesNotContain(baseSignature + "\": {", text);
            Assert.Contains("\"Score\"", text);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CachedScores_DoNotCrossIntoAnotherTargetSet()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-ctx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var cachePath = Path.Combine(tempDir, "genome-cache.json");

        try
        {
            var preset = Base();

            static async Task<int> Run(EvolutionEngine engine, ZapretPreset preset, EvolutionSettings settings, string dir)
            {
                var progress = new SyncProgress();
                await engine.RunAsync([preset], dir, settings, dir, progress, CancellationToken.None);
                return progress.Events.Max(p => p.DiskCacheHits);
            }

            // Первый прогон: всё измеряется, кэш пуст.
            var store = new EvolutionStore(cachePath, Path.Combine(tempDir, "population.json"));

            // Первый прогон: всё измеряется, кэш пуст.
            var first = await Run(new EvolutionEngine(new ScriptedProbe(_ => false), store, new PresetExporter()),
                preset, Settings("www.youtube.com"), tempDir);
            Assert.Equal(0, first);

            // Другие хосты — прежние оценки не годятся, всё измеряется заново.
            var second = await Run(new EvolutionEngine(new ScriptedProbe(_ => false), store, new PresetExporter()),
                preset, Settings("discord.com"), tempDir);
            Assert.Equal(0, second);

            // Те же хосты — базовый геном и его ровни берутся из кэша.
            var third = await Run(new EvolutionEngine(new ScriptedProbe(_ => false), store, new PresetExporter()),
                preset, Settings("www.youtube.com"), tempDir);
            Assert.True(third >= 1, "оценки первого прогона должны были вернуться из файла");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void IsBetter_IgnoresNoiseButSeesRealGains()
    {
        PresetIndividual Ind(double score, int passed, long latency) => new()
        {
            Genes = new Dictionary<string, PresetGene>(),
            FitnessScore = score,
            ProbesPassed = passed,
            AvgLatencyMs = latency
        };

        var baseline = Ind(0.80, 8, 120);

        Assert.False(EvolutionComparison.IsBetter(Ind(0.80, 8, 118), baseline), "2 мс — шум");
        Assert.False(EvolutionComparison.IsBetter(Ind(0.81, 8, 120), baseline), "0,01 балла — шум");
        Assert.False(EvolutionComparison.IsBetter(Ind(0.70, 7, 20), baseline), "меньше хостов — хуже при любом пинге");

        Assert.True(EvolutionComparison.IsBetter(Ind(0.80, 9, 400), baseline), "больше хостов — лучше при любом пинге");
        Assert.True(EvolutionComparison.IsBetter(Ind(0.85, 8, 120), baseline), "заметный прирост фитнеса");
        Assert.False(EvolutionComparison.IsBetter(Ind(0.80, 8, 90), baseline), "пинг ниже на четверть сам по себе — не повод: он уже в фитнесе");
        Assert.False(EvolutionComparison.IsBetter(Ind(0.80, 8, 120), baseline), "ровно то же — не лучше");
        Assert.False(EvolutionComparison.IsBetter(new PresetIndividual { Genes = new Dictionary<string, PresetGene>() }, baseline), "неоценённая не лучше");
    }

    /// Синхронный приёмник отчётов: Progress<T> доставляет через контекст и не успевает к проверкам.
    private sealed class SyncProgress : IProgress<EvolutionProgress>
    {
        public List<EvolutionProgress> Events { get; } = [];
        public void Report(EvolutionProgress value) => Events.Add(value);
    }

    private sealed class ScriptedProbe(Func<string, bool> shouldFail) : IFitnessProbe
    {
        private readonly HashSet<string> _signatures = new(StringComparer.Ordinal);

        public int Calls { get; private set; }
        public IReadOnlyCollection<string> Signatures => _signatures;
        public string ZapretRoot => Path.GetTempPath();
        public string WinwsPath => Path.Combine(Path.GetTempPath(), "missing-winws2.exe");

        public Task<ProbeOutcome> ProbeHostAsync(string host, int timeoutSeconds = 4, CancellationToken ct = default) =>
            Task.FromResult(new ProbeOutcome { Success = false, LatencyMs = 10, Detail = "simulated" });

        public Task<FitnessResult> EvaluateAsync(PresetIndividual individual, ZapretPreset templatePreset, EvolutionSettings settings, CancellationToken ct)
        {
            Calls++;
            var signature = individual.GetGenomeSignature();

            if (shouldFail(signature))
            {
                return Task.FromResult(new FitnessResult
                {
                    Score = 0,
                    Passed = 0,
                    Total = settings.TargetHosts.Count,
                    HostResults = settings.TargetHosts.ToDictionary(h => h, _ => new ProbeOutcome { Success = false, Detail = "winws2 не поднялся" }, StringComparer.OrdinalIgnoreCase),
                    EngineFailed = true,
                    EngineFailure = "winws2 не поднялся"
                });
            }

            _signatures.Add(signature);

            return Task.FromResult(new FitnessResult
            {
                Score = 0.6,
                Passed = settings.TargetHosts.Count,
                Total = settings.TargetHosts.Count,
                AvgLatencyMs = 100,
                HostResults = settings.TargetHosts.ToDictionary(h => h, _ => new ProbeOutcome { Success = true, LatencyMs = 100, Detail = "OK" }, StringComparer.OrdinalIgnoreCase)
            });
        }

        public Task<CrossServiceSynergyResult> VerifySynergyAsync(PresetIndividual individual, ZapretPreset templatePreset, EvolutionSettings settings, CancellationToken ct) =>
            Task.FromResult(new CrossServiceSynergyResult { IsAllPassed = true, PassedCount = 1, TotalCount = 1, SynergyScore = 1, Verdict = "OK" });
    }
}
