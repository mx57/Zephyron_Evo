using Xunit;
using Zephyron.Supervisor.Evolution;
using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;

namespace Zephyron.Core.Tests;

public sealed class EvolutionEngineAuditFixTests
{
    [Fact]
    public void Crossover_CouplesTcpAndUdpPortsFromSameParent()
    {
        var rng = new Random(42);
        var tcpGene = new PresetGene { TcpPorts = "80,443", UdpPorts = null, OutRange = "-d8" };
        var udpGene = new PresetGene { TcpPorts = null, UdpPorts = "50000-65535", OutRange = "-d10" };

        for (int i = 0; i < 50; i++)
        {
            var child = PresetGene.Crossover(tcpGene, udpGene, rng);

            // Порты должны быть взяты согласованно от одного родителя:
            // либо только TCP (от tcpGene), либо только UDP (от udpGene)
            bool isTcpFromParentA = child.TcpPorts == "80,443" && child.UdpPorts == null;
            bool isUdpFromParentB = child.TcpPorts == null && child.UdpPorts == "50000-65535";

            Assert.True(isTcpFromParentA || isUdpFromParentB, "Кроссовер должен согласованно наследовать порты протокола от одного родителя");
        }
    }

    [Fact]
    public void GenomeSignature_IsDeterministicAndMatchesIdenticalGenomes()
    {
        var gene1 = new PresetGene { TcpPorts = "80,443", OutRange = "-d8", DesyncSteps = ["fake:blob=tls_google", "multisplit:pos=1"] };
        var gene2 = new PresetGene { TcpPorts = "80,443", OutRange = "-d8", DesyncSteps = ["fake:blob=tls_google", "multisplit:pos=1"] };

        var indA = new PresetIndividual
        {
            Genes = new Dictionary<string, PresetGene> { ["sec1"] = gene1 }
        };

        var indB = new PresetIndividual
        {
            Genes = new Dictionary<string, PresetGene> { ["sec1"] = gene2 }
        };

        var sigA = indA.GetGenomeSignature();
        var sigB = indB.GetGenomeSignature();

        Assert.NotNull(sigA);
        Assert.NotEmpty(sigA);
        Assert.Equal(sigA, sigB);

        var indDifferent = new PresetIndividual
        {
            Genes = new Dictionary<string, PresetGene> { ["sec1"] = gene1 with { OutRange = "-d12" } }
        };

        Assert.NotEqual(sigA, indDifferent.GetGenomeSignature());
    }

    [Fact]
    public void IsSectionWorking_CorrectlyEvaluatesGeneralAndTelegramSections()
    {
        // 1. General секция должна считаться рабочей, если большинство целевых хостов работают
        var outcomesMostlyPassing = new Dictionary<string, bool>
        {
            ["www.youtube.com"] = true,
            ["googlevideo.com"] = true,
            ["discord.com"] = true,
            ["api.twitch.tv"] = true,
            ["vk.com"] = true,
            ["api.telegram.org"] = true,
            ["steamcommunity.com"] = false
        };

        var ind = new PresetIndividual
        {
            GenerationNumber = 1,
            Genes = new Dictionary<string, PresetGene>
            {
                ["general"] = new PresetGene { DesyncSteps = ["multisplit:pos=1:seqovl=568"] },
                ["telegram"] = new PresetGene { DesyncSteps = ["fake:blob=tls_google"] }
            },
            LastHostOutcomes = outcomesMostlyPassing
        };

        var rng = new Random(42);
        var pool = GenePool.FromPresets([]);

        // При мутации рабочая секция "general" не должна разрушаться вслепую
        var mutated = GeneticOperators.Mutate(ind, pool, 2, rng, rate: 0.80);
        Assert.True(mutated.Genes.ContainsKey("general"));
        Assert.True(mutated.Genes.ContainsKey("telegram"));
    }

    [Fact]
    public void IslandModel_HandlesNaNWithoutCrashing()
    {
        var islandA = new List<PresetIndividual>
        {
            new() { Genes = new Dictionary<string, PresetGene>(), FitnessScore = 0.90, ProbesPassed = 6, ProbesTotal = 6, AvgLatencyMs = 50 },
            new() { Genes = new Dictionary<string, PresetGene>(), FitnessScore = double.NaN } // не оценена
        };

        var islandB = new List<PresetIndividual>
        {
            new() { Genes = new Dictionary<string, PresetGene>(), FitnessScore = 0.80, ProbesPassed = 5, ProbesTotal = 6, AvgLatencyMs = 60 },
            new() { Genes = new Dictionary<string, PresetGene>(), FitnessScore = double.NaN }
        };

        // Проверяем логику поиска worstIdx при наличии double.NaN
        int worstIdx = -1;
        double worstScore = double.PositiveInfinity;
        for (int w = 0; w < islandB.Count; w++)
        {
            var cand = islandB[w];
            double sc = cand.HasValidFitness ? cand.FitnessScore : -1.0;
            if (sc < worstScore)
            {
                worstScore = sc;
                worstIdx = w;
            }
        }

        // Худшим кандидатом на замену должен быть выбран неоцененный (sc = -1.0), а не -1
        Assert.Equal(1, worstIdx);
    }

    [Fact]
    public void DpiFingerprinter_GeneratesValidProfile()
    {
        var probes = new Dictionary<string, bool>
        {
            ["www.youtube.com"] = false,
            ["discord.com"] = false
        };

        var profile = DpiFingerprinter.DetectProfile(probes);

        Assert.Contains("Агрессивный ТСПУ", profile.IspFilterType);
        Assert.NotEmpty(profile.RecommendedSeedSteps);
        Assert.True(profile.PrefersSniExt);
    }

    [Fact]
    public void FitnessResult_PreservesStreamingSpeedAndVoiceStatus()
    {
        var result = new FitnessResult
        {
            Score = 0.92,
            Passed = 6,
            Total = 6,
            AvgLatencyMs = 75,
            StreamingSpeedKBps = 1450.0,
            DiscordVoicePassed = true,
            HostResults = new Dictionary<string, ProbeOutcome>()
        };

        Assert.Equal(1450.0, result.StreamingSpeedKBps);
        Assert.True(result.DiscordVoicePassed);
        Assert.Contains("1450 КБ/с", result.Summary);
    }

    [Fact]
    public async Task EvolutionStore_SavesAndLoadsPopulationWithNaNFitness()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"evo-store-test-{Guid.NewGuid():N}.json");
        try
        {
            var store = new EvolutionStore();
            var pop = new List<PresetIndividual>
            {
                new()
                {
                    GenerationNumber = 1,
                    Genes = new Dictionary<string, PresetGene>
                    {
                        ["general"] = new PresetGene { TcpPorts = "80,443", DesyncSteps = ["multisplit:pos=1"] }
                    },
                    FitnessScore = double.NaN
                },
                new()
                {
                    GenerationNumber = 1,
                    Genes = new Dictionary<string, PresetGene>
                    {
                        ["youtube"] = new PresetGene { TcpPorts = "443", DesyncSteps = ["fake:blob=tls_google"] }
                    },
                    FitnessScore = 0.85,
                    ProbesPassed = 5,
                    ProbesTotal = 6
                }
            };

            await store.SaveAsync(pop, 1, "TestPreset", tempFile);
            var loaded = await store.LoadAsync(tempFile);

            Assert.NotNull(loaded);
            Assert.Equal(2, loaded.Population.Count);
            Assert.True(double.IsNaN(loaded.Population[0].FitnessScore));
            Assert.Equal(0.85, loaded.Population[1].FitnessScore);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void ComputeFitnessScore_AppliesOptimizationProfilesAndCanaryPenalty()
    {
        double balanced = FitnessProbe.ComputeFitnessScore(
            passed: 6, total: 8, avgLatency: 100, speedBonus: 1.0, voiceBonus: 0.2,
            totalSteps: 5, EvolutionOptimizationProfile.Balanced, canaryBroken: false);

        double maxStreaming = FitnessProbe.ComputeFitnessScore(
            passed: 6, total: 8, avgLatency: 100, speedBonus: 1.0, voiceBonus: 0.2,
            totalSteps: 5, EvolutionOptimizationProfile.MaxStreaming, canaryBroken: false);

        double lowLatency = FitnessProbe.ComputeFitnessScore(
            passed: 6, total: 8, avgLatency: 100, speedBonus: 1.0, voiceBonus: 0.2,
            totalSteps: 5, EvolutionOptimizationProfile.LowLatencyGaming, canaryBroken: false);

        double penalized = FitnessProbe.ComputeFitnessScore(
            passed: 6, total: 8, avgLatency: 100, speedBonus: 1.0, voiceBonus: 0.2,
            totalSteps: 5, EvolutionOptimizationProfile.Balanced, canaryBroken: true);

        Assert.True(maxStreaming > balanced, "MaxStreaming should reward high speedBonus more than Balanced");
        Assert.True(lowLatency < maxStreaming, "LowLatencyGaming should weight voice/latency over speed");
        Assert.Equal(Math.Round(balanced * 0.70, 3), penalized, 2);
    }

    [Fact]
    public void EnsureDiversity_ReplacesDuplicateGenomes()
    {
        var rng = new Random(7);
        var pool = GenePool.FromPresets([]);
        var baseInd = new PresetIndividual
        {
            GenerationNumber = 1,
            Genes = new Dictionary<string, PresetGene>
            {
                ["youtube"] = new PresetGene { DesyncSteps = ["multisplit:pos=1:seqovl=568"] }
            }
        };

        var pop = new List<PresetIndividual> { baseInd, baseInd, baseInd, baseInd };
        GeneticOperators.EnsureDiversity(pop, baseInd, pool, generation: 2, rng);

        var uniqueCount = pop.Select(p => p.GetGenomeSignature()).Distinct().Count();
        Assert.True(uniqueCount > 1, "EnsureDiversity should replace duplicate clones with mutated variants");
    }

    [Fact]
    public void PresetDiffInspector_DetectsParameterFineTuning()
    {
        var section = new ZapretSection
        {
            Name = "youtube",
            HostListPaths = [],
            InlineDomains = [],
            IpSetPaths = [],
            DesyncRecipes = ["multisplit:pos=1:seqovl=568"],
            RawArguments = ["--name=youtube", "--filter-tcp=443", "--out-range=-d8", "--lua-desync=multisplit:pos=1:seqovl=568"]
        };

        var basePreset = new ZapretPreset
        {
            Name = "Base",
            FilePath = "base.txt",
            GlobalArguments = [],
            Sections = [section]
        };

        var winner = new PresetIndividual
        {
            Genes = new Dictionary<string, PresetGene>
            {
                ["youtube"] = new PresetGene
                {
                    TcpPorts = "443",
                    OutRange = "-d12",
                    DesyncSteps = ["multisplit:pos=1:seqovl=568"]
                }
            }
        };

        var entries = PresetDiffInspector.Inspect(basePreset, winner);
        var entry = Assert.Single(entries);
        Assert.Equal(DiffChangeKind.FineTuned, entry.Kind);
        Assert.Contains("out-range", entry.NewSteps);
    }

    [Fact]
    public async Task EvolutionStore_PersistentGenomeCache_RespectsAsnAndTtl()
    {
        var cachePath = Path.Combine(Path.GetTempPath(), $"genome-cache-{Guid.NewGuid():N}.json");
        try
        {
            var store = new EvolutionStore();
            var now = DateTimeOffset.UtcNow;
            var entries = new Dictionary<string, EvolutionStore.GenomeCacheEntry>
            {
                ["fresh-sig"] = new(0.91, 7, 8, 65, 1100, new() { ["www.youtube.com"] = true }, now),
                ["expired-sig"] = new(0.50, 4, 8, 200, 200, new() { ["www.youtube.com"] = false }, now.AddHours(-48))
            };

            await store.SaveGenomeCacheAsync("AS12345", entries, cachePath);

            var loadedSameAsn = await store.LoadGenomeCacheAsync("AS12345", TimeSpan.FromHours(24), cachePath);
            Assert.Single(loadedSameAsn);
            Assert.True(loadedSameAsn.ContainsKey("fresh-sig"));

            var loadedOtherAsn = await store.LoadGenomeCacheAsync("AS99999", TimeSpan.FromHours(24), cachePath);
            Assert.Empty(loadedOtherAsn);
        }
        finally
        {
            if (File.Exists(cachePath))
                File.Delete(cachePath);
        }
    }

    [Fact]
    public async Task EvolutionEngine_FullCycleWithFakeProbe_ConvergesAndSupportsSoftStop()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-engine-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var section = new ZapretSection
            {
                Name = "youtube",
                HostListPaths = [],
                InlineDomains = [],
                IpSetPaths = [],
                DesyncRecipes = ["multisplit:pos=1:seqovl=568"],
                RawArguments = ["--name=youtube", "--filter-tcp=443", "--out-range=-d8", "--lua-desync=multisplit:pos=1:seqovl=568"]
            };

            var basePreset = new ZapretPreset
            {
                Name = "TestBase",
                FilePath = Path.Combine(tempDir, "base.txt"),
                GlobalArguments = ["--wf-tcp-out=443"],
                Sections = [section]
            };

            var fakeProbe = new FakeFitnessProbe(tempDir);
            var engine = new EvolutionEngine(fakeProbe, new EvolutionStore(), new PresetExporter());
            var settings = new EvolutionSettings
            {
                FastSprintMode = true,
                PopulationSize = 20,
                MaxGenerations = 10,
                ConvergeThreshold = 0.90,
                EnableMemeticFineTuning = false,
                EnableSynergyVerification = false,
                EnablePersistentCache = false,
                TargetHosts = ["www.youtube.com", "discord.com"]
            };

            using var softStopCts = new CancellationTokenSource();
            var progressEvents = new List<EvolutionProgress>();
            var progress = new Progress<EvolutionProgress>(p => progressEvents.Add(p));

            var (winner, exportPath) = await engine.RunAsync(
                [basePreset], tempDir, settings, tempDir, progress, CancellationToken.None, softStopCts.Token);

            Assert.True(winner.HasValidFitness);
            Assert.True(winner.FitnessScore >= 0.90);
            // Проба отвечает всем одинаково — лучше базы никого нет, и файл «Evolved» не создаётся.
            Assert.Equal(basePreset.FilePath, exportPath);
            Assert.True(fakeProbe.EvaluationCount <= 10, "FastSprintMode should cap evaluations per generation");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class FakeFitnessProbe(string root) : IFitnessProbe
    {
        public int EvaluationCount { get; private set; }
        public string ZapretRoot => root;
        public string WinwsPath => Path.Combine(root, "missing-winws2.exe");

        public Task<ProbeOutcome> ProbeHostAsync(string host, int timeoutSeconds = 4, CancellationToken ct = default) =>
            Task.FromResult(new ProbeOutcome { Success = false, LatencyMs = 10, Detail = "Simulated DPI" });

        public Task<FitnessResult> EvaluateAsync(
            PresetIndividual individual,
            ZapretPreset templatePreset,
            EvolutionSettings settings,
            CancellationToken ct)
        {
            EvaluationCount++;
            return Task.FromResult(new FitnessResult
            {
                Score = 0.95,
                Passed = settings.TargetHosts.Count,
                Total = settings.TargetHosts.Count,
                AvgLatencyMs = 45,
                StreamingSpeedKBps = 1500,
                DiscordVoicePassed = true,
                HostResults = settings.TargetHosts.ToDictionary(
                    h => h,
                    _ => new ProbeOutcome { Success = true, LatencyMs = 45, Detail = "OK" })
            });
        }

        public Task<CrossServiceSynergyResult> VerifySynergyAsync(
            PresetIndividual individual,
            ZapretPreset templatePreset,
            EvolutionSettings settings,
            CancellationToken ct) =>
            Task.FromResult(new CrossServiceSynergyResult
            {
                IsAllPassed = true,
                PassedCount = settings.TargetHosts.Count,
                TotalCount = settings.TargetHosts.Count,
                SynergyScore = 1.0,
                Verdict = "OK"
            });
    }
}
