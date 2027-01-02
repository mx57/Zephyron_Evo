using Zephyron.Supervisor.Evolution;
using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Скорость потока меряется только у финалистов. В поколениях особи оцениваются без неё
/// (компонент выходит из фитнеса, веса остальных перенормируются), а победитель, база,
/// кандидаты доводки и сертификация — со скоростью, и все финальные сравнения идут
/// по одной шкале.
/// </summary>
public sealed class EvolutionThroughputFinalistsTests
{
    [Fact]
    public void MeasuredComponents_KeepTheOldFormula()
    {
        // Баланс: 0,55·1 + 0,20·0,5 + 0,10·0,5 + 0,10·(1 − 50/1450) + 0,05·0,8 = 0,8366
        double score = FitnessProbe.ComputeFitnessScore(
            passed: 8, total: 8, avgLatency: 100, speedBonus: 0.5, voiceBonus: 0.5, totalSteps: 5,
            profile: EvolutionOptimizationProfile.Balanced, canaryBroken: false);

        Assert.Equal(0.837, score, 3);
    }

    [Fact]
    public void UnmeasuredSpeed_DoesNotCapThePerfectIndividual()
    {
        // Прежде особь без замера скорости получала за неё нейтральные 0,5: идеальный кандидат
        // набирал 0,55 + 0,1 + 0,1 + 0,05 + 0,1 = 0,90, и порог схождения 0,92 был недостижим.
        double withSpeed = FitnessProbe.ComputeFitnessScore(
            passed: 8, total: 8, avgLatency: 50, speedBonus: 1.0, voiceBonus: 1.0, totalSteps: 0,
            profile: EvolutionOptimizationProfile.Balanced, canaryBroken: false, speedMeasured: true, voiceMeasured: true);

        double withoutSpeed = FitnessProbe.ComputeFitnessScore(
            passed: 8, total: 8, avgLatency: 50, speedBonus: 0.5, voiceBonus: 1.0, totalSteps: 0,
            profile: EvolutionOptimizationProfile.Balanced, canaryBroken: false, speedMeasured: false, voiceMeasured: true);

        double withoutBoth = FitnessProbe.ComputeFitnessScore(
            passed: 8, total: 8, avgLatency: 50, speedBonus: 0.5, voiceBonus: 0.5, totalSteps: 0,
            profile: EvolutionOptimizationProfile.Balanced, canaryBroken: false, speedMeasured: false, voiceMeasured: false);

        Assert.Equal(1.0, withSpeed, 3);
        Assert.Equal(1.0, withoutSpeed, 3);
        Assert.Equal(1.0, withoutBoth, 3);
    }

    [Fact]
    public void UnmeasuredSpeed_LeavesTheRankingToTheRest()
    {
        // Два кандидата с равным числом хостов: без скорости выше тот, у кого меньше задержка.
        double fast = FitnessProbe.ComputeFitnessScore(
            passed: 6, total: 8, avgLatency: 60, speedBonus: 0.5, voiceBonus: 1.0, totalSteps: 2,
            profile: EvolutionOptimizationProfile.Balanced, canaryBroken: false, speedMeasured: false, voiceMeasured: true);

        double slow = FitnessProbe.ComputeFitnessScore(
            passed: 6, total: 8, avgLatency: 900, speedBonus: 0.5, voiceBonus: 1.0, totalSteps: 2,
            profile: EvolutionOptimizationProfile.Balanced, canaryBroken: false, speedMeasured: false, voiceMeasured: true);

        Assert.True(fast > slow + 0.05, $"{fast} должно быть заметно выше {slow}");
    }

    [Fact]
    public void ThrottledSpeed_StillPunishesTheFinalist()
    {
        double quick = FitnessProbe.ComputeFitnessScore(
            passed: 8, total: 8, avgLatency: 50, speedBonus: 1.0, voiceBonus: 1.0, totalSteps: 0,
            profile: EvolutionOptimizationProfile.Balanced, canaryBroken: false);

        double throttled = FitnessProbe.ComputeFitnessScore(
            passed: 8, total: 8, avgLatency: 50, speedBonus: 0.25, voiceBonus: 1.0, totalSteps: 0,
            profile: EvolutionOptimizationProfile.Balanced, canaryBroken: false);

        Assert.True(quick - throttled > 0.1, "замедление стоит финалисту не меньше 0,15 балла");
    }

    [Fact]
    public void ContextKey_SeparatesTheTwoScales()
    {
        var preset = new ZapretPreset
        {
            Name = "Base",
            FilePath = "base.txt",
            GlobalArguments = [],
            Sections = []
        };

        var measured = EvolutionComparison.ContextKey(preset, new EvolutionSettings());
        var deferred = EvolutionComparison.ContextKey(preset, new EvolutionSettings { SkipThroughputProbe = true });
        var again = EvolutionComparison.ContextKey(preset, new EvolutionSettings());

        Assert.NotEqual(measured, deferred);
        Assert.Equal(measured, again);
    }

    [Fact]
    public void WithoutThroughput_CopiesTheSettingsAndLeavesTheOriginal()
    {
        var settings = new EvolutionSettings
        {
            MaxGenerations = 7,
            MutationRate = 0.3,
            TargetHosts = ["www.youtube.com", "discord.com"]
        };

        var generations = settings.WithoutThroughput();

        Assert.True(generations.SkipThroughputProbe);
        Assert.False(settings.SkipThroughputProbe);
        Assert.Equal(7, generations.MaxGenerations);
        Assert.Equal(0.3, generations.MutationRate);
        Assert.Equal(settings.TargetHosts, generations.TargetHosts);
        Assert.NotSame(settings, generations);
    }

    private static ZapretPreset Base() => new()
    {
        Name = "TestBase",
        FilePath = "base.txt",
        GlobalArguments = ["--wf-tcp-out=443"],
        Sections =
        [
            new ZapretSection
            {
                Name = "youtube",
                HostListPaths = [],
                InlineDomains = [],
                IpSetPaths = [],
                DesyncRecipes = ["multisplit:pos=1"],
                RawArguments = ["--name=youtube", "--filter-tcp=443", "--lua-desync=multisplit:pos=1"]
            }
        ]
    };

    private static EvolutionSettings Settings => new()
    {
        FastSprintMode = true,
        PopulationSize = 6,
        MaxGenerations = 2,
        StagnationLimit = 2,
        EnableMemeticFineTuning = true,
        EnableSynergyVerification = false,
        EnablePersistentCache = false,
        TargetHosts = ["www.youtube.com", "discord.com", "api.twitch.tv"]
    };

    private sealed class SyncProgress : IProgress<EvolutionProgress>
    {
        public List<EvolutionProgress> Events { get; } = [];
        public void Report(EvolutionProgress value) => Events.Add(value);
        public EvolutionProgress? Final => Events.LastOrDefault(e => e.IsComplete);
    }

    /// <summary>
    /// Проба, отвечающая по шкале замера: поколение (без скорости) — 0,50, финалист — 0,90;
    /// геному с двумя шагами — все хосты, остальным — половина. Запоминает режим каждого вызова.
    /// </summary>
    private sealed class ScaleProbe(bool mutantsWin = true) : IFitnessProbe
    {
        public List<bool> WithoutSpeed { get; } = [];

        public string ZapretRoot => Path.GetTempPath();
        public string WinwsPath => Path.Combine(Path.GetTempPath(), "missing-winws2.exe");

        public Task<ProbeOutcome> ProbeHostAsync(string host, int timeoutSeconds = 4, CancellationToken ct = default) =>
            Task.FromResult(new ProbeOutcome { Success = false, LatencyMs = 10, Detail = "simulated" });

        public Task<FitnessResult> EvaluateAsync(PresetIndividual individual, ZapretPreset templatePreset, EvolutionSettings settings, CancellationToken ct)
        {
            WithoutSpeed.Add(settings.SkipThroughputProbe);

            bool mutant = individual.Genes.Values.Sum(g => g.DesyncSteps.Count) >= 2;
            int passed = !mutantsWin || mutant ? settings.TargetHosts.Count : Math.Max(1, settings.TargetHosts.Count / 2);

            return Task.FromResult(new FitnessResult
            {
                Score = settings.SkipThroughputProbe ? 0.50 : 0.90,
                Passed = passed,
                Total = settings.TargetHosts.Count,
                AvgLatencyMs = 100,
                StreamingSpeedKBps = settings.SkipThroughputProbe ? 0 : 900,
                HostResults = settings.TargetHosts.Select((h, i) => (h, i)).ToDictionary(
                    x => x.h,
                    x => new ProbeOutcome { Success = x.i < passed, LatencyMs = 100, Detail = "simulated" },
                    StringComparer.OrdinalIgnoreCase)
            });
        }

        public Task<CrossServiceSynergyResult> VerifySynergyAsync(PresetIndividual individual, ZapretPreset templatePreset, EvolutionSettings settings, CancellationToken ct) =>
            Task.FromResult(new CrossServiceSynergyResult { IsAllPassed = true, PassedCount = 1, TotalCount = 1, SynergyScore = 1, Verdict = "OK" });
    }

    private static string Temp()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"evo-speed-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task GenerationsGoWithoutSpeed_FinalistsWithIt()
    {
        string tempDir = Temp();

        try
        {
            var probe = new ScaleProbe();
            var progress = new SyncProgress();
            var engine = new EvolutionEngine(probe, new EvolutionStore(Path.Combine(tempDir, "c.json"), Path.Combine(tempDir, "p.json")), new PresetExporter());

            var (winner, _) = await engine.RunAsync([Base()], tempDir, Settings, tempDir, progress, CancellationToken.None);

            Assert.NotEmpty(probe.WithoutSpeed);

            // Оценки поколений идут без скорости, финалисты — со скоростью, и режим
            // переключается один раз: после первого финального замера поколений уже нет.
            int lastGeneration = probe.WithoutSpeed.LastIndexOf(true);
            int firstFinalist = probe.WithoutSpeed.IndexOf(false);

            Assert.True(lastGeneration >= 0, "оценки поколений были");
            Assert.True(firstFinalist >= 0, "финальные замеры были");
            Assert.Equal(firstFinalist, lastGeneration + 1);

            // Победитель: первый замер перед доводкой, кандидаты доводки, второй замер при сверке —
            // не меньше трёх оценок со скоростью.
            Assert.True(probe.WithoutSpeed.Count(skip => !skip) >= 3, $"оценок со скоростью: {probe.WithoutSpeed.Count(skip => !skip)}");

            // Итоговая карточка — по шкале финалистов, а не поколений.
            Assert.Equal(0.90, progress.Final!.BestFitness, 3);
            Assert.Equal(0.90, winner.FitnessScore, 3);
            Assert.True(winner.StreamingSpeedKBps > 0, "скорость победителя — из финального замера");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task BaseIsTheBest_ItsCardIsOnTheFinalistScaleToo()
    {
        string tempDir = Temp();

        try
        {
            var probe = new ScaleProbe(mutantsWin: false);
            var progress = new SyncProgress();
            var settings = Settings;
            settings.EnableMemeticFineTuning = false;

            // Никто не лучше базы: мутанты открывают те же хосты с тем же баллом.
            var engine = new EvolutionEngine(probe, new EvolutionStore(Path.Combine(tempDir, "c.json"), Path.Combine(tempDir, "p.json")), new PresetExporter());
            var (winner, exportPath) = await engine.RunAsync([Base()], tempDir, settings, tempDir, progress, CancellationToken.None);

            Assert.True(progress.Final?.Improved == false, progress.Final?.Phase);
            Assert.Equal("base.txt", exportPath);
            Assert.Equal(0.90, progress.Final!.BaselineFitness!.Value, 3);
            Assert.Equal(0.90, progress.Final.BestFitness, 3);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
