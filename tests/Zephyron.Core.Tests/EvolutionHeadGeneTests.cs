using Zephyron.Supervisor.Evolution;
using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Первый профиль пресета лежит в голове файла, до первого --new, вперемешку с глобальными ключами,
/// и читатель относит всю голову к GlobalArguments. Прежде геном строился только из секций,
/// и шаги этого профиля не мутировали и не скрещивались — хотя у «general ALT» в голове стоит
/// общий профиль TLS или QUIC. Теперь первый профиль — обычный ген под ключом HeadKey.
/// </summary>
public sealed class EvolutionHeadGeneTests
{
    private const string Fake = "fake:blob=tls_google:repeats=6";
    private const string Split = "multisplit:pos=2";
    private const string Disorder = "multidisorder:pos=1,midsld:seqovl=1";
    private const string LuaLib = "--lua-init=@lua/zapret-lib.lua";
    private const string Blob = "--blob=tls_google:@bin/tls_clienthello_www_google_com.bin";
    private const string HeadName = "YouTube · видео (googlevideo.com)";

    /// Голова по образцу «general ALT»: глобальные ключи, затем первый профиль — общая секция TLS.
    private static List<string> Head(params string[] steps) =>
    [
        LuaLib,
        "--lua-init=@lua/zapret-antidpi.lua",
        Blob,
        "--name=" + HeadName,
        "--filter-tcp=80,443",
        "--hostlist=lists/googlevideo.txt",
        "--out-range=-d8",
        .. steps.Select(step => "--lua-desync=" + step)
    ];

    private static ZapretSection Section(string name, params string[] steps) => new()
    {
        Name = name,
        HostListPaths = [],
        InlineDomains = [],
        IpSetPaths = [],
        DesyncRecipes = steps,
        RawArguments = [$"--name={name}", "--filter-tcp=443", "--out-range=-d8", .. steps.Select(step => "--lua-desync=" + step)]
    };

    private static ZapretPreset Preset(IReadOnlyList<string> head, params ZapretSection[] sections) => new()
    {
        Name = "Head",
        FilePath = "head.txt",
        GlobalArguments = head,
        Sections = sections
    };

    /// Особь с тем же геномом, но с другим рецептом первого профиля.
    private static PresetIndividual WithHeadSteps(PresetIndividual original, params string[] steps) => new()
    {
        GenerationNumber = original.GenerationNumber,
        Genes = new Dictionary<string, PresetGene>(original.Genes, StringComparer.OrdinalIgnoreCase)
        {
            [PresetIndividual.HeadKey] = original.Genes[PresetIndividual.HeadKey] with { DesyncSteps = steps }
        }
    };

    /// Приём → модуль, как по разбору папки движка: у шаблона подключены zapret-lib и zapret-antidpi.
    private static readonly Dictionary<string, string> Providers = new(StringComparer.Ordinal)
    {
        ["pass"] = "zapret-lib.lua",
        ["fake"] = "zapret-antidpi.lua",
        ["multisplit"] = "zapret-antidpi.lua",
        ["multidisorder"] = "zapret-antidpi.lua",
        ["syndata"] = "zapret-antidpi.lua"
    };

    private static int At(IReadOnlyList<string> arguments, string argument) =>
        Enumerable.Range(0, arguments.Count).First(i => arguments[i] == argument);

    private static string Describe(IReadOnlyList<string> expected, IReadOnlyList<string> actual)
    {
        int at = 0;
        while (at < Math.Min(expected.Count, actual.Count) && expected[at] == actual[at])
            at++;

        return $"первое расхождение в аргументе {at}:" + Environment.NewLine
            + "  было:  " + (at < expected.Count ? expected[at] : "<конец>") + Environment.NewLine
            + "  стало: " + (at < actual.Count ? actual[at] : "<конец>");
    }

    private static void AssertSameArguments(IReadOnlyList<string> expected, IReadOnlyList<string> actual, string context = "")
    {
        Assert.True(expected.SequenceEqual(actual), context + Environment.NewLine + Describe(expected, actual));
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

    // (a) Какие головы дают ген

    [Fact]
    public void HeadWithTlsProfile_IsAGene()
    {
        var preset = Preset(Head(Fake, Split), Section("discord.com", "multisplit:pos=1"));

        var individual = PresetIndividual.FromPreset(preset);

        Assert.Equal(2, individual.Genes.Count);
        Assert.True(individual.Genes.ContainsKey("discord.com"));

        var gene = individual.Genes[PresetIndividual.HeadKey];
        Assert.Equal(new[] { Fake, Split }, gene.DesyncSteps);
        Assert.Equal("80,443", gene.TcpPorts);
        Assert.Equal("-d8", gene.OutRange);
        Assert.Null(gene.UdpPorts);
    }

    [Fact]
    public void NamelessHead_IsStillAGene()
    {
        // Правило секций отсекает безымянную секцию; у головы имени может не быть — решают шаги.
        var head = Head(Fake).Where(a => !a.StartsWith("--name=", StringComparison.Ordinal)).ToList();
        var individual = PresetIndividual.FromPreset(Preset(head, Section("discord.com", "multisplit:pos=1")));

        Assert.Equal(new[] { Fake }, individual.Genes[PresetIndividual.HeadKey].DesyncSteps);
    }

    [Fact]
    public void HeadOfGlobalKeysOnly_IsNoGene()
    {
        var individual = PresetIndividual.FromPreset(Preset([LuaLib, Blob], Section("discord.com", "multisplit:pos=1")));

        Assert.DoesNotContain(PresetIndividual.HeadKey, individual.Genes.Keys);
        Assert.Single(individual.Genes);
    }

    [Fact]
    public void PassHead_IsNoGene()
    {
        // «Исключения домены (RU сайты)» — pass: как и секция-исключение, голове ген не положен.
        var individual = PresetIndividual.FromPreset(Preset(Head("pass"), Section("discord.com", "multisplit:pos=1")));

        Assert.DoesNotContain(PresetIndividual.HeadKey, individual.Genes.Keys);
        Assert.Single(individual.Genes);
    }

    [Fact]
    public void HeadWithoutDesyncSteps_IsNoGene()
    {
        // Профиль-фильтр без шагов: мутировать нечего, а добавленный шаг превратил бы его в рецепт.
        var head = new[] { LuaLib, "--filter-tcp=80,443", "--hostlist=lists/general.txt" };
        var individual = PresetIndividual.FromPreset(Preset(head, Section("discord.com", "multisplit:pos=1")));

        Assert.DoesNotContain(PresetIndividual.HeadKey, individual.Genes.Keys);
        Assert.Single(individual.Genes);
    }

    // (b) Немутант воспроизводит файл

    [Fact]
    public void UnmutatedIndividual_ReproducesTheHeadElementByElement()
    {
        if (Repository() is not { } root)
            return;

        var files = Directory.GetFiles(Path.Combine(root, "presets"), "*.txt");
        Assert.NotEmpty(files);

        int withHead = 0;
        int withoutHead = 0;

        foreach (var file in files)
        {
            var preset = new PresetReader().Load(file);
            var rebuilt = PresetIndividual.FromPreset(preset).ToPreset(preset);
            string name = Path.GetFileName(file);

            // Глобальные ключи — на своих местах, ключи профиля между ними — те же.
            AssertSameArguments(preset.GlobalArguments, rebuilt.GlobalArguments, name);

            // И вся командная строка — та же.
            AssertSameArguments(WinwsCommandLine.Build(preset), WinwsCommandLine.Build(rebuilt), name);

            if (PresetIndividual.HeadSection(preset) is null)
                withoutHead++;
            else
                withHead++;
        }

        // Оба случая среди поставляемых пресетов есть: головы pass («Исключения домены») и рабочие головы.
        Assert.True(withHead > 0, "среди пресетов должны быть головы с шагами десинка");
        Assert.True(withoutHead > 0, "среди пресетов должны быть головы pass");
    }

    [Fact]
    public void UnmutatedIndividual_ReproducesInterleavedHeadExactly()
    {
        // Голова «white sni (circular)»: между глобальными ключами стоит --writable — ключ профиля.
        var head = new List<string> { "--ctrack-disable=0", "--writable=user/winws2", "--ipcache-lifetime=8400", "--name=x", "--filter-tcp=443", "--lua-desync=" + Fake };
        var preset = Preset(head, Section("discord.com", "multisplit:pos=1"));

        var rebuilt = PresetIndividual.FromPreset(preset).ToPreset(preset);

        AssertSameArguments(head, rebuilt.GlobalArguments);
        AssertSameArguments(WinwsCommandLine.Build(preset), WinwsCommandLine.Build(rebuilt));
    }

    // (c) Изменённый шаг встаёт на своё место

    [Fact]
    public void ChangedHeadStep_LandsInItsPlaceInTheHead()
    {
        var preset = Preset(Head(Fake, Split), Section("discord.com", "multisplit:pos=1"));
        var original = PresetIndividual.FromPreset(preset);
        var pool = GenePool.ForPreset(preset, Providers);
        Assert.True(pool.IsRunnable([Disorder]));

        var evolved = WithHeadSteps(original, Fake, Disorder);
        var rebuilt = evolved.ToPreset(preset);

        // Меняется ровно один элемент — тот, где стоял заменённый шаг; --lua-init остаётся где был.
        Assert.Equal(preset.GlobalArguments.Count, rebuilt.GlobalArguments.Count);
        int step = At(preset.GlobalArguments, "--lua-desync=" + Split);
        Assert.Equal("--lua-desync=" + Disorder, rebuilt.GlobalArguments[step]);

        for (int i = 0; i < preset.GlobalArguments.Count; i++)
        {
            if (i != step)
                Assert.Equal(preset.GlobalArguments[i], rebuilt.GlobalArguments[i]);
        }

        Assert.Equal(At(preset.GlobalArguments, LuaLib), At(rebuilt.GlobalArguments, LuaLib));

        // Секции тела файла не затронуты.
        AssertSameArguments(preset.Sections[0].RawArguments, rebuilt.Sections[0].RawArguments);

        // В командной строке новый шаг — в первом профиле, до секций тела.
        var line = WinwsCommandLine.Build(rebuilt);
        Assert.Contains("--lua-desync=" + Disorder, line);
        Assert.DoesNotContain("--lua-desync=" + Split, line);
        Assert.True(At(line, "--lua-desync=" + Disorder) < At(line, "--name=discord.com"));
    }

    // (d) Число шагов меняется

    [Fact]
    public void ThirdStep_IsInsertedRightAfterTheSecond()
    {
        // Глобальный ключ после шагов: остаток встаёт за вторым шагом, в его контексте --payload,
        // а не в конец головы — иначе шаг оказался бы по другую сторону от --blob.
        const string trailingBlob = "--blob=quic_google:@bin/quic_initial_www_google_com.bin";
        var head = new List<string>
        {
            LuaLib, "--name=Domain Quic", "--filter-udp=443", "--hostlist=lists/list-general.txt", "--payload=quic_initial",
            "--lua-desync=fake:blob=quic_google:repeats=4", "--lua-desync=fake:blob=quic_google3:repeats=1",
            trailingBlob
        };
        var preset = Preset(head, Section("general", "multisplit:pos=1"));
        var original = PresetIndividual.FromPreset(preset);
        const string third = "send:repeats=1:dir=out";

        var rebuilt = WithHeadSteps(original, "fake:blob=quic_google:repeats=4", "fake:blob=quic_google3:repeats=1", third).ToPreset(preset);

        int second = At(rebuilt.GlobalArguments, "--lua-desync=fake:blob=quic_google3:repeats=1");
        Assert.Equal(second + 1, At(rebuilt.GlobalArguments, "--lua-desync=" + third));
        Assert.Equal(rebuilt.GlobalArguments.Count - 1, At(rebuilt.GlobalArguments, trailingBlob));
        Assert.Equal(head.Count + 1, rebuilt.GlobalArguments.Count);
        Assert.Equal(At(head, LuaLib), At(rebuilt.GlobalArguments, LuaLib));
        Assert.Equal(At(head, "--payload=quic_initial"), At(rebuilt.GlobalArguments, "--payload=quic_initial"));
    }

    [Fact]
    public void FewerHeadSteps_DropTheExtraOnesAndKeepTheGlobals()
    {
        var preset = Preset(Head(Fake, Split), Section("discord.com", "multisplit:pos=1"));
        var original = PresetIndividual.FromPreset(preset);

        var rebuilt = WithHeadSteps(original, Disorder).ToPreset(preset);

        // Голова с одним шагом — ровно голова шаблона, где оба прежних шага заменены одним.
        AssertSameArguments(Head(Disorder), rebuilt.GlobalArguments);

        // И в командной строке прежних шагов головы больше нет.
        var line = WinwsCommandLine.Build(rebuilt);
        Assert.Contains("--lua-desync=" + Disorder, line);
        Assert.DoesNotContain("--lua-desync=" + Fake, line);
        Assert.DoesNotContain("--lua-desync=" + Split, line);
    }

    // (e) Отчёт «Было / Стало»

    [Fact]
    public void DiffInspector_ReportsTheHeadFirstUnderAReadableName()
    {
        var preset = Preset(Head(Fake, Split), Section("discord.com", "multisplit:pos=1"));
        var original = PresetIndividual.FromPreset(preset);
        var evolved = WithHeadSteps(original, Fake, Disorder);

        var entries = PresetDiffInspector.Inspect(preset, evolved);

        var head = entries[0];
        Assert.Equal($"{PresetDiffInspector.HeadEntryName}: {HeadName}", head.SectionName);
        Assert.Equal($"{Fake}; {Split}", head.OldSteps);
        Assert.Equal($"{Fake}; {Disorder}", head.NewSteps);
        Assert.NotEqual(DiffChangeKind.Unchanged, head.Kind);

        // Секция тела не менялась — «сохранена», на своём месте после головы.
        var section = entries[1];
        Assert.Equal("discord.com", section.SectionName);
        Assert.Equal(DiffChangeKind.Unchanged, section.Kind);
    }

    [Fact]
    public void DiffInspector_WinnerWithoutHeadGene_ReportsTheHeadUnchanged()
    {
        var preset = Preset(Head(Fake, Split), Section("discord.com", "multisplit:pos=1"));
        var winner = new PresetIndividual
        {
            Genes = new Dictionary<string, PresetGene> { ["discord.com"] = PresetGene.FromSection(preset.Sections[0]) }
        };

        var head = PresetDiffInspector.Inspect(preset, winner)[0];

        Assert.Equal($"{PresetDiffInspector.HeadEntryName}: {HeadName}", head.SectionName);
        Assert.Equal(DiffChangeKind.Unchanged, head.Kind);
        Assert.Equal(head.OldSteps, head.NewSteps);
    }

    [Fact]
    public void DiffInspector_NamelessHead_IsNamedWithoutAProfileName()
    {
        var head = Head(Fake).Where(a => !a.StartsWith("--name=", StringComparison.Ordinal)).ToList();
        var preset = Preset(head);
        var original = PresetIndividual.FromPreset(preset);

        var entry = PresetDiffInspector.Inspect(preset, WithHeadSteps(original, Disorder))[0];

        Assert.Equal(PresetDiffInspector.HeadEntryName, entry.SectionName);
        Assert.Equal(Fake, entry.OldSteps);
        Assert.Equal(Disorder, entry.NewSteps);
    }

    // (f) Экспорт

    [Fact]
    public void ExportedFile_OfUnmutatedIndividual_RunsTheSameLine()
    {
        if (Repository() is not { } root)
            return;

        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-head-plain-{Guid.NewGuid():N}");
        try
        {
            foreach (var file in Directory.GetFiles(Path.Combine(root, "presets"), "*.txt"))
            {
                var preset = new PresetReader().Load(file);
                string name = Path.GetFileName(file);

                var path = new PresetExporter().Export(PresetIndividual.FromPreset(preset), preset, tempDir);
                var reloaded = new PresetReader().Load(path);

                // Первый профиль из головы и первая секция тела — два профиля, а не один:
                // прежде секция тела дописывалась в голову без --new и сливалась с её профилем.
                Assert.Equal(preset.Sections.Count, reloaded.Sections.Count);
                AssertSameArguments(WinwsCommandLine.Build(preset), WinwsCommandLine.Build(reloaded), name);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ExportedFile_HeadOfGlobalKeysOnly_KeepsTheSectionRightAfterIt()
    {
        // Голова из одних глобальных ключей: первая секция идёт сразу за ней, без --new —
        // иначе первым профилем winws2 был бы пустой.
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-head-globals-{Guid.NewGuid():N}");
        try
        {
            var preset = Preset([LuaLib, Blob], Section("discord.com", "multisplit:pos=1"));

            var path = new PresetExporter().Export(PresetIndividual.FromPreset(preset), preset, tempDir);
            var reloaded = new PresetReader().Load(path);

            Assert.Equal(preset.GlobalArguments.Count + preset.Sections[0].RawArguments.Count, reloaded.GlobalArguments.Count);
            Assert.Empty(reloaded.Sections);
            AssertSameArguments(WinwsCommandLine.Build(preset), WinwsCommandLine.Build(reloaded));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ExportedFile_CarriesTheEvolvedHead()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"evo-head-{Guid.NewGuid():N}");
        try
        {
            var preset = Preset(Head(Fake, Split), Section("discord.com", "multisplit:pos=1"));
            var original = PresetIndividual.FromPreset(preset);
            var evolved = WithHeadSteps(original, Fake, Disorder);

            var path = new PresetExporter().Export(evolved, preset, tempDir);

            var reloaded = new PresetReader().Load(path);

            var head = PresetIndividual.HeadSection(reloaded);
            Assert.NotNull(head);
            Assert.Equal(new[] { Fake, Disorder }, head!.DesyncRecipes);

            Assert.Contains("--lua-desync=" + Disorder, reloaded.GlobalArguments);
            Assert.DoesNotContain("--lua-desync=" + Split, reloaded.GlobalArguments);

            // Глобальные ключи доехали до файла.
            Assert.Contains(LuaLib, reloaded.GlobalArguments);
            Assert.Contains(Blob, reloaded.GlobalArguments);

            // Файл запускается той же строкой, что и особь.
            AssertSameArguments(WinwsCommandLine.Build(evolved.ToPreset(preset)), WinwsCommandLine.Build(reloaded));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    // Геном и операторы

    [Fact]
    public void Signature_IncludesTheHeadGene()
    {
        var preset = Preset(Head(Fake, Split), Section("discord.com", "multisplit:pos=1"));
        var original = PresetIndividual.FromPreset(preset);

        Assert.Equal(original.GetGenomeSignature(), PresetIndividual.FromGenome(original).GetGenomeSignature());
        Assert.NotEqual(original.GetGenomeSignature(), WithHeadSteps(original, Fake, Disorder).GetGenomeSignature());
    }

    [Fact]
    public void Operators_TolerateAnIndividualWithoutTheHeadGene()
    {
        var preset = Preset(Head(Fake, Split), Section("discord.com", "multisplit:pos=1"));
        var withHead = PresetIndividual.FromPreset(preset);

        var genes = new Dictionary<string, PresetGene>(withHead.Genes, StringComparer.OrdinalIgnoreCase);
        genes.Remove(PresetIndividual.HeadKey);
        var withoutHead = new PresetIndividual { Genes = genes };

        var pool = GenePool.ForPreset(preset, Providers);
        var rng = new Random(1);

        // Кроссовер: ген достаётся от того родителя, у которого он есть.
        var (child1, child2) = GeneticOperators.Crossover(withHead, withoutHead, 1, rng, rate: 1.0);
        Assert.Equal(new[] { Fake, Split }, child1.Genes[PresetIndividual.HeadKey].DesyncSteps);
        Assert.Equal(new[] { Fake, Split }, child2.Genes[PresetIndividual.HeadKey].DesyncSteps);

        // Особь без головы: мутация и сборка не падают, голова остаётся как в шаблоне.
        var mutated = GeneticOperators.Mutate(withoutHead, pool, 1, rng, rate: 1.0);
        Assert.DoesNotContain(PresetIndividual.HeadKey, mutated.Genes.Keys);
        AssertSameArguments(preset.GlobalArguments, withoutHead.ToPreset(preset).GlobalArguments);

        // Элита и разнообразие: в популяции есть особи без головы — ничего не падает.
        PresetIndividual Evaluated(PresetIndividual source, double score) => new()
        {
            GenerationNumber = source.GenerationNumber,
            Genes = source.Genes,
            FitnessScore = score
        };

        var population = new List<PresetIndividual>
        {
            Evaluated(withHead, 0.6),
            Evaluated(PresetIndividual.FromGenome(withHead), 0.6),
            Evaluated(withoutHead, 0.9),
            Evaluated(withHead, 0.6)
        };

        GeneticOperators.EnsureDiversity(population, withHead, pool, 1, rng);
        Assert.Contains(population, i => i.Genes.ContainsKey(PresetIndividual.HeadKey));

        var elite = GeneticOperators.Elite(population, 2);
        Assert.Equal(2, elite.Count);
        Assert.Same(population[2], elite[0]);
        Assert.Contains(elite, i => i.Genes.ContainsKey(PresetIndividual.HeadKey));
    }

    [Fact]
    public void Mutate_WithAllScope_ChangesTheHeadLikeAnyOtherGene()
    {
        var preset = Preset(Head(Fake, Split), Section("discord.com", "multisplit:pos=1"));
        var original = PresetIndividual.FromPreset(preset);
        var pool = GenePool.ForPreset(preset, Providers);
        string before = original.Genes[PresetIndividual.HeadKey].GetSignature();

        foreach (string? scope in new string?[] { null, "all" })
        {
            bool changed = false;
            for (int seed = 0; seed < 100 && !changed; seed++)
            {
                var mutated = GeneticOperators.Mutate(original, pool, 1, new Random(seed), rate: 1.0, targetSection: scope);
                changed = mutated.Genes[PresetIndividual.HeadKey].GetSignature() != before;
            }

            Assert.True(changed, $"первый профиль должен мутировать вместе со всеми (охват: {scope ?? "все"})");
        }
    }

    [Fact]
    public void Mutate_WithTargetScope_LeavesTheHeadAlone()
    {
        var preset = Preset(Head(Fake, Split), Section("discord.com", "multisplit:pos=1"));
        var original = PresetIndividual.FromPreset(preset);
        var pool = GenePool.ForPreset(preset, Providers);
        string before = original.Genes[PresetIndividual.HeadKey].GetSignature();

        for (int seed = 0; seed < 50; seed++)
        {
            var mutated = GeneticOperators.Mutate(original, pool, 1, new Random(seed), rate: 1.0, targetSection: "youtube");
            Assert.Equal(before, mutated.Genes[PresetIndividual.HeadKey].GetSignature());

            var (child1, child2) = GeneticOperators.Crossover(original, original, 1, new Random(seed), rate: 1.0, targetSection: "youtube");
            Assert.Equal(before, child1.Genes[PresetIndividual.HeadKey].GetSignature());
            Assert.Equal(before, child2.Genes[PresetIndividual.HeadKey].GetSignature());
        }
    }

    [Fact]
    public void HeadMutations_AreRunnableOnTheTemplate()
    {
        var preset = Preset(Head(Fake, Split), Section("discord.com", "multisplit:pos=1"));
        var original = PresetIndividual.FromPreset(preset);
        var pool = GenePool.ForPreset(preset, Providers);

        // Пул ограничен шаблоном: без белых приёмов (нет zapret-16kb.lua) и без чужих образцов.
        Assert.False(pool.Capabilities!.Runs(["white_sandwich:blob=tls_google"]));
        Assert.False(pool.Capabilities.Runs(["fake:blob=tls_max:repeats=4"]));

        for (int seed = 0; seed < 200; seed++)
        {
            var mutated = GeneticOperators.Mutate(original, pool, 1, new Random(seed), rate: 1.0);
            Assert.True(pool.IsRunnable(mutated.Genes[PresetIndividual.HeadKey].DesyncSteps),
                $"seed {seed}: {string.Join("; ", mutated.Genes[PresetIndividual.HeadKey].DesyncSteps)}");
        }
    }

    [Fact]
    public void ShippedPresets_HeadMutationsStayRunnable()
    {
        if (Repository() is not { } root)
            return;

        foreach (var file in Directory.GetFiles(Path.Combine(root, "presets"), "*.txt"))
        {
            var preset = new PresetReader().Load(file);
            var original = PresetIndividual.FromPreset(preset);
            if (!original.Genes.ContainsKey(PresetIndividual.HeadKey))
                continue;

            var pool = GenePool.ForPreset(preset);

            for (int seed = 0; seed < 20; seed++)
            {
                var mutated = GeneticOperators.Mutate(original, pool, 1, new Random(seed), rate: 1.0);
                Assert.True(pool.IsRunnable(mutated.Genes[PresetIndividual.HeadKey].DesyncSteps),
                    $"{Path.GetFileName(file)}, seed {seed}: {string.Join("; ", mutated.Genes[PresetIndividual.HeadKey].DesyncSteps)}");
            }
        }
    }
}
