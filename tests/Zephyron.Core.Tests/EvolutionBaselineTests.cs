using Zephyron.Supervisor.Evolution;
using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Итог эволюции сверяется с базой и подтверждается вторым замером: «лучше» — это когда
/// победитель открывает больше либо уверенно выше по фитнесу, а не когда замер шевельнулся.
/// </summary>
public sealed class EvolutionBaselineTests
{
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
                DesyncRecipes = ["multisplit:pos=1:seqovl=568"],
                RawArguments = ["--name=youtube", "--filter-tcp=443", "--out-range=-d8", "--lua-desync=multisplit:pos=1:seqovl=568"]
            }
        ]
    };

    private static EvolutionSettings Settings => new()
    {
        FastSprintMode = true,
        PopulationSize = 8,
        MaxGenerations = 3,
        StagnationLimit = 2,
        EnableMemeticFineTuning = false,
        EnableSynergyVerification = false,
        EnablePersistentCache = false,
        TargetHosts = ["www.youtube.com", "discord.com", "api.twitch.tv", "vk.com"]
    };

    private sealed class SyncProgress : IProgress<EvolutionProgress>
    {
        public List<EvolutionProgress> Events { get; } = [];
        public void Report(EvolutionProgress value) => Events.Add(value);
        public EvolutionProgress? Final => Events.LastOrDefault(e => e.IsComplete);
    }

    /// Проба: базе — половина хостов, геному с двумя и более шагами — все; шум ±0,01.
    private sealed class TwoStepsWin(double noise) : IFitnessProbe
    {
        public string ZapretRoot => Path.GetTempPath();
        public string WinwsPath => Path.Combine(Path.GetTempPath(), "missing-winws2.exe");

        public Task<ProbeOutcome> ProbeHostAsync(string host, int timeoutSeconds = 4, CancellationToken ct = default) =>
            Task.FromResult(new ProbeOutcome { Success = false, LatencyMs = 10, Detail = "simulated" });

        public Task<FitnessResult> EvaluateAsync(PresetIndividual individual, ZapretPreset templatePreset, EvolutionSettings settings, CancellationToken ct)
        {
            int steps = individual.Genes.Values.Sum(g => g.DesyncSteps.Count);
            int passed = steps >= 2 ? settings.TargetHosts.Count : settings.TargetHosts.Count / 2;
            double score = (steps >= 2 ? 0.95 : 0.50) + (Random.Shared.NextDouble() - 0.5) * noise;

            return Task.FromResult(new FitnessResult
            {
                Score = score,
                Passed = passed,
                Total = settings.TargetHosts.Count,
                AvgLatencyMs = 100,
                HostResults = settings.TargetHosts.Select((h, i) => (h, i)).ToDictionary(
                    x => x.h,
                    x => new ProbeOutcome { Success = x.i < passed, LatencyMs = 100, Detail = x.i < passed ? "страница 200" : "соединение сброшено" },
                    StringComparer.OrdinalIgnoreCase)
            });
        }

        public Task<CrossServiceSynergyResult> VerifySynergyAsync(PresetIndividual individual, ZapretPreset templatePreset, EvolutionSettings settings, CancellationToken ct) =>
            Task.FromResult(new CrossServiceSynergyResult { IsAllPassed = true, PassedCount = 1, TotalCount = 1, SynergyScore = 1, Verdict = "OK" });
    }

    [Fact]
    public async Task BetterMutant_IsExportedAndMarkedImproved()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-better-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var preset = Base();
            var progress = new SyncProgress();
            var engine = new EvolutionEngine(new TwoStepsWin(0.02), new EvolutionStore(Path.Combine(tempDir, "c.json"), Path.Combine(tempDir, "p.json")), new PresetExporter());

            var (winner, exportPath) = await engine.RunAsync([preset], tempDir, Settings, tempDir, progress, CancellationToken.None);

            Assert.True(progress.Final?.Improved == true, progress.Final?.Phase);
            Assert.NotEqual(preset.FilePath, exportPath);
            Assert.True(File.Exists(exportPath));
            Assert.True(winner.Genes.Values.Sum(g => g.DesyncSteps.Count) >= 2);
            Assert.NotNull(progress.Final?.BaselineIndividual);
            Assert.True(progress.Final.BaselineIndividual.ProbesPassed < winner.ProbesPassed);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task NothingBetterThanBase_NoEvolvedFileAndHonestVerdict()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-same-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var preset = Base();
            var progress = new SyncProgress();
            // Все геномы получают одинаковый ответ: лучше базы никого нет.
            var engine2 = new EvolutionEngine(new ConstantProbe(), new EvolutionStore(Path.Combine(tempDir, "c2.json"), Path.Combine(tempDir, "p2.json")), new PresetExporter());
            var (winner, exportPath) = await engine2.RunAsync([preset], tempDir, Settings, tempDir, progress, CancellationToken.None);

            Assert.True(progress.Final?.Improved == false);
            Assert.Contains("не создавался", progress.Final!.Phase);
            Assert.Equal(preset.FilePath, exportPath);
            Assert.Empty(Directory.GetFiles(tempDir, "Evolved*.txt"));
            Assert.Equal(PresetIndividual.FromPreset(preset).GetGenomeSignature(), winner.GetGenomeSignature());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task NoiseWithinMargin_IsNotAnImprovement()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-noise-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var preset = Base();
            var progress = new SyncProgress();
            // Шум ±0,01 при равных хостах: прежнее правило (пинг в точности) сменило бы победителя, новое — нет.
            var engine = new EvolutionEngine(new ConstantProbe(0.02), new EvolutionStore(Path.Combine(tempDir, "c.json"), Path.Combine(tempDir, "p.json")), new PresetExporter());

            var (winner, exportPath) = await engine.RunAsync([preset], tempDir, Settings, tempDir, progress, CancellationToken.None);

            Assert.Equal(preset.FilePath, exportPath);
            Assert.Equal(PresetIndividual.FromPreset(preset).GetGenomeSignature(), winner.GetGenomeSignature());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Stagnation_StopsEarly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-stag-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var preset = Base();
            var progress = new SyncProgress();
            var probe = new ConstantProbe();
            var engine = new EvolutionEngine(probe, new EvolutionStore(Path.Combine(tempDir, "c.json"), Path.Combine(tempDir, "p.json")), new PresetExporter());

            var settings = Settings;
            settings.MaxGenerations = 4;
            settings.StagnationLimit = 2;
            await engine.RunAsync([preset], tempDir, settings, tempDir, progress, CancellationToken.None);

            Assert.Contains(progress.Events, e => e.Phase.Contains("рекорд не растёт"));
            Assert.True(probe.Calls < 4 * settings.PopulationSize, "останов на стагнации должен съэкономить поколения");
        }
        finally
        {
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class ConstantProbe(double noise = 0.0) : IFitnessProbe
    {
        public int Calls { get; private set; }
        public string ZapretRoot => Path.GetTempPath();
        public string WinwsPath => Path.Combine(Path.GetTempPath(), "missing-winws2.exe");

        public Task<ProbeOutcome> ProbeHostAsync(string host, int timeoutSeconds = 4, CancellationToken ct = default) =>
            Task.FromResult(new ProbeOutcome { Success = false, LatencyMs = 10, Detail = "simulated" });

        public Task<FitnessResult> EvaluateAsync(PresetIndividual individual, ZapretPreset templatePreset, EvolutionSettings settings, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new FitnessResult
            {
                Score = 0.90 + (Random.Shared.NextDouble() - 0.5) * noise,
                Passed = settings.TargetHosts.Count,
                Total = settings.TargetHosts.Count,
                AvgLatencyMs = 80 + (long)(Random.Shared.NextDouble() * 40),
                HostResults = settings.TargetHosts.ToDictionary(h => h, _ => new ProbeOutcome { Success = true, LatencyMs = 90, Detail = "страница 200" }, StringComparer.OrdinalIgnoreCase)
            });
        }

        public Task<CrossServiceSynergyResult> VerifySynergyAsync(PresetIndividual individual, ZapretPreset templatePreset, EvolutionSettings settings, CancellationToken ct) =>
            Task.FromResult(new CrossServiceSynergyResult { IsAllPassed = true, PassedCount = 1, TotalCount = 1, SynergyScore = 1, Verdict = "OK" });
    }
}

public sealed class EvolutionHonestyTests
{
    /// Сертификатору нужен только пробник и пути; движка нет — dry-run пропускается.
    [Fact]
    public async Task Certificate_NeverInventsSpeed()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-cert-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var probe = new NoSpeedProbe();
            var certifier = new PresetQualityCertifier(probe, tempDir, Path.Combine(tempDir, "missing-winws2.exe"));
            var preset = new ZapretPreset
            {
                Name = "Base",
                FilePath = "base.txt",
                GlobalArguments = [],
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

            var certificate = await certifier.CertifyAsync(PresetIndividual.FromPreset(preset), preset,
                new EvolutionSettings { TargetHosts = ["www.youtube.com"] }, CancellationToken.None);

            Assert.Equal(0, certificate.StreamingSpeedKBps);
            Assert.DoesNotContain(certificate.QualityBadges, b => b.Contains("КБ/с"));
            Assert.DoesNotContain(certificate.Verdict, "КБ/с");
            Assert.Contains(certificate.QualityBadges, b => b.Contains("не замерялась"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class NoSpeedProbe : Zephyron.Supervisor.Evolution.IFitnessProbe
    {
        public string ZapretRoot => Path.GetTempPath();
        public string WinwsPath => Path.Combine(Path.GetTempPath(), "missing-winws2.exe");

        public Task<ProbeOutcome> ProbeHostAsync(string host, int timeoutSeconds = 4, CancellationToken ct = default) =>
            Task.FromResult(new ProbeOutcome { Success = true, LatencyMs = 100, Detail = "OK" });

        public Task<FitnessResult> EvaluateAsync(PresetIndividual individual, ZapretPreset templatePreset, EvolutionSettings settings, CancellationToken ct) =>
            Task.FromResult(new FitnessResult
            {
                Score = 0.8,
                Passed = settings.TargetHosts.Count,
                Total = settings.TargetHosts.Count,
                AvgLatencyMs = 100,
                StreamingSpeedKBps = 0,
                HostResults = settings.TargetHosts.ToDictionary(h => h, _ => new ProbeOutcome { Success = true, LatencyMs = 100, Detail = "OK" }, StringComparer.OrdinalIgnoreCase)
            });

        public Task<CrossServiceSynergyResult> VerifySynergyAsync(PresetIndividual individual, ZapretPreset templatePreset, EvolutionSettings settings, CancellationToken ct) =>
            Task.FromResult(new CrossServiceSynergyResult { IsAllPassed = true, PassedCount = 1, TotalCount = 1, SynergyScore = 1, Verdict = "OK" });
    }
}
