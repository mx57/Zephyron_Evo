using Zephyron.Supervisor.Evolution;
using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Пул генов предлагает только то, что шаблон исполнит: приёмы из подключённых модулей
/// и объявленные образцы. Неисполнимый кандидат гасит winws2 на старте («desync function
/// does not exist») и получает ноль — эволюция ищет среди мёртвых (02.01).
/// </summary>
public sealed class GenePoolAvailabilityTests
{
    private static readonly Dictionary<string, string> Providers = new(StringComparer.Ordinal)
    {
        ["pass"] = "zapret-lib.lua",
        ["fake"] = "zapret-antidpi.lua",
        ["multisplit"] = "zapret-antidpi.lua",
        ["multidisorder"] = "zapret-antidpi.lua",
        ["syndata"] = "zapret-antidpi.lua",
        ["hostfakesplit_multi"] = "zapret-multishake.lua",
        ["white_sandwich"] = "zapret-16kb.lua",
        ["flood_white"] = "zapret-16kb.lua"
    };

    private static ZapretPreset Preset(
        string blobs = "--blob=tls_google:@bin/tls_clienthello_www_google_com.bin",
        string modules = "--lua-init=@lua/zapret-lib.lua\n--lua-init=@lua/zapret-antidpi.lua\n--lua-init=@lua/zapret-multishake.lua",
        params string[] sections) =>
        new()
        {
            Name = "Pool",
            FilePath = "pool.txt",
            GlobalArguments = blobs.Split('\n').Concat(modules.Split('\n')).ToList(),
            Sections = sections.Select((name, i) => new ZapretSection
            {
                Name = name,
                HostListPaths = [],
                InlineDomains = [],
                IpSetPaths = [],
                DesyncRecipes = ["multisplit:pos=1:seqovl=568"],
                RawArguments =
                [
                    $"--name={name}",
                    "--filter-tcp=443",
                    "--out-range=-d8",
                    "--lua-desync=multisplit:pos=1:seqovl=568"
                ]
            }).ToList()
        };

    [Fact]
    public void ForPreset_DropsRecipesWithUndeclaredBlobOrDisconnectedModule()
    {
        var pool = GenePool.ForPreset(Preset(sections: ["youtube"]), Providers);

        Assert.All(pool.KnownRecipeSteps, steps => Assert.True(pool.IsRunnable(steps)));

        Assert.DoesNotContain(pool.KnownRecipeSteps, steps => steps.Any(s => s.Contains("white_sandwich")));
        Assert.DoesNotContain(pool.KnownRecipeSteps, steps => steps.Any(s => s.Contains("tls_teamspeak")));
        Assert.DoesNotContain(pool.KnownRecipeSteps, steps => steps.Any(s => s.Contains("tls_max")));

        // Что осталось — работает на этом шаблоне.
        Assert.Contains(pool.KnownRecipeSteps, steps => steps.SequenceEqual(["multisplit:pos=1:seqovl=568"]));
        Assert.Contains(pool.KnownRecipeSteps, steps => steps.SequenceEqual(["syndata:blob=tls_google"]));

        // Образцы — только объявленные (плюс встроенные winws2).
        Assert.Contains("tls_google", pool.KnownBlobs);
        Assert.DoesNotContain("tls_max", pool.KnownBlobs);

        Assert.Contains(pool.RejectedReasons, r => r.StartsWith("образец tls_max"));
        Assert.Contains(pool.RejectedReasons, r => r.StartsWith("приём white_sandwich"));
    }

    [Fact]
    public void ForPreset_WithoutEngineScan_KeepsOnlyWhatPresetAlreadyRuns()
    {
        // Движок не разобран: приём, которого пресет не применяет, добавляться не может.
        var pool = GenePool.ForPreset(Preset(sections: ["general"]));

        Assert.All(pool.KnownRecipeSteps, steps => Assert.True(pool.IsRunnable(steps)));
        Assert.Contains(pool.KnownRecipeSteps, steps => steps.SequenceEqual(["multisplit:pos=1:seqovl=568"]));
        Assert.DoesNotContain(pool.KnownRecipeSteps, steps => steps.Any(s => s.StartsWith("fake:")));
        Assert.Contains(pool.RejectedReasons, r => r.StartsWith("приём fake"));
    }

    [Fact]
    public void ForPreset_DonorRecipeEntersOnlyWhenTemplateCanRunIt()
    {
        var template = Preset(sections: ["general"]);
        var donor = new ZapretPreset
        {
            Name = "Donor",
            FilePath = "donor.txt",
            GlobalArguments = ["--lua-init=@lua/zapret-lib.lua", "--lua-init=@lua/zapret-antidpi.lua", "--blob=tls_teamspeak:@bin/x.bin"],
            Sections =
            [
                new ZapretSection
                {
                    Name = "steam",
                    HostListPaths = [],
                    InlineDomains = [],
                    IpSetPaths = [],
                    DesyncRecipes = ["fake:blob=tls_teamspeak:repeats=4"],
                    RawArguments = ["--name=steam", "--lua-desync=fake:blob=tls_teamspeak:repeats=4"]
                }
            ]
        };

        var pool = GenePool.ForPreset(template, [template, donor], Providers);

        Assert.DoesNotContain(pool.KnownRecipeSteps, steps => steps.Any(s => s.Contains("tls_teamspeak")));
        Assert.Contains(pool.RejectedReasons, r => r.StartsWith("образец tls_teamspeak"));
    }

    [Fact]
    public void InlineHexBlob_NeedsNoDeclaration()
    {
        var preset = Preset(blobs: "", sections: ["general"]);
        var capabilities = GenePoolCapabilities.Of(preset, Providers);

        Assert.True(capabilities.Runs("fake:blob=0x00000000:repeats=11"));
        Assert.False(capabilities.Runs("fake:blob=tls_google"));
    }

    [Fact]
    public void SectionRecipes_NeverOfferWhatTemplateCannotRun()
    {
        var pool = GenePool.ForPreset(Preset(sections: ["youtube"]), Providers);

        foreach (var steps in pool.GetRecipesForSection("youtube"))
            Assert.True(pool.IsRunnable(steps));

        Assert.DoesNotContain(pool.GetRecipesForSection("youtube"), steps => steps.Any(s => s.Contains("white_sandwich")));
        Assert.NotEmpty(pool.GetRecipesForSection("youtube"));

        // Секции-исключения по-прежнему получают только pass.
        Assert.Equal(["pass"], Assert.Single(pool.GetRecipesForSection("Исключения домены")));
    }

    [Fact]
    public void RecommendedBlob_NeverLeavesDeclaredSet()
    {
        var pool = GenePool.ForPreset(Preset(sections: ["youtube"]), Providers);
        var rng = new Random(7);

        foreach (var host in new[] { "youtube", "discord.com", "steam", "twitch", "unknown.example" })
        {
            for (int i = 0; i < 50; i++)
            {
                var blob = pool.GetRecommendedBlobForHost(host, rng);
                Assert.NotNull(blob);
                Assert.Contains(blob!, pool.KnownBlobs);
            }
        }
    }

    [Fact]
    public void RecommendedBlob_IsNullWhenPresetDeclaresNothing()
    {
        var pool = GenePool.ForPreset(Preset(blobs: "", sections: ["youtube"]), Providers);
        Assert.DoesNotContain("tls_google", pool.KnownBlobs);

        Assert.Null(pool.GetRecommendedBlobForHost("youtube", new Random(1)));
    }

    [Fact]
    public void MutateBlobRef_WithoutDeclaredBlobs_LeavesGeneUnchanged()
    {
        var pool = GenePool.ForPreset(Preset(blobs: "", sections: ["youtube"]), Providers);
        var gene = new PresetGene { DesyncSteps = ["fake:blob=fake_default_tls:repeats=2"] };

        // Мутация образца нечего подставить: каждый шаг остаётся исполнимым на шаблоне.
        for (int i = 0; i < 200; i++)
        {
            var mutated = gene.Mutate(pool, new Random(i), "youtube");
            // Шаг мог быть и удалён (пустой набор — секция ничего не делает), но не подменён на неисполнимый.
            Assert.All(mutated.DesyncSteps, step => Assert.True(pool.IsRunnable([step]), step));
        }
    }

    [Fact]
    public void DpiSeedSteps_AreRunnableOnShippedStylePreset()
    {
        var pool = GenePool.ForPreset(
            Preset(blobs: "--blob=tls_google:@bin/a.bin\n--blob=tls_max:@bin/b.bin", sections: ["youtube"]),
            Providers);
        var failing = DpiFingerprinter.DetectProfile(new Dictionary<string, bool>
        {
            ["www.youtube.com"] = false,
            ["discord.com"] = false
        });

        Assert.All(failing.RecommendedSeedSteps, step => Assert.True(pool.IsRunnable([step])));
    }

    private static string? Repository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Zephyron.sln")))
                return directory.FullName;
        }

        return null;
    }

    [Fact]
    public void ShippedPresets_PoolNeverOffersUndeclaredBlobs()
    {
        if (Repository() is not { } root)
            return;

        foreach (var file in Directory.GetFiles(Path.Combine(root, "presets"), "*.txt"))
        {
            var preset = new PresetReader().Load(file);
            var pool = GenePool.ForPreset(preset);
            var declared = LuaModules.BlobsOf(preset);

            Assert.NotEmpty(pool.KnownRecipeSteps);

            foreach (var steps in pool.KnownRecipeSteps)
            {
                foreach (var step in steps)
                {
                    foreach (var blob in GenePoolCapabilities.BlobsOf(step))
                        Assert.True(declared.Contains(blob), $"{Path.GetFileName(file)}: {step}");
                }
            }
        }
    }
}
