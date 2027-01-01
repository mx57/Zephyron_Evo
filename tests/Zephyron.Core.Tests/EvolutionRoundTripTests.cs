using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Особь без мутаций — это тот же пресет: командная строка winws2 не меняется.
/// Прежде сборка секции из гена дописывала ключи, которых в ней не было
/// (--out-range, --payload, --filter-tcp), а все --ipset заменяла последним, —
/// и «эволюционировавший» пресет отличался от исходного ещё до всякой эволюции.
/// </summary>
public sealed class EvolutionRoundTripTests
{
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
    public void UnmutatedIndividual_BuildsTheSameCommandLine()
    {
        if (Repository() is not { } root)
            return;

        var files = Directory.GetFiles(Path.Combine(root, "presets"), "*.txt");
        Assert.NotEmpty(files);

        foreach (var file in files)
        {
            var preset = new PresetReader().Load(file);
            var rebuilt = PresetIndividual.FromPreset(preset).ToPreset(preset);

            var expected = WinwsCommandLine.Build(preset);
            var actual = WinwsCommandLine.Build(rebuilt);

            Assert.True(expected.SequenceEqual(actual), Path.GetFileName(file) + Environment.NewLine + Describe(expected, actual));
        }
    }

    [Fact]
    public void SectionWithSeveralIpsets_KeepsThemAll()
    {
        var section = new ZapretSection
        {
            Name = "Исключения айпи",
            HostListPaths = [],
            InlineDomains = [],
            IpSetPaths = ["lists/ipset-ru.txt", "lists/ipset-dns.txt", "lists/ipset-exclude.txt"],
            DesyncRecipes = ["pass"],
            IsPassThrough = true,
            RawArguments =
            [
                "--name=Исключения айпи",
                "--filter-tcp=80,443-65535",
                "--ipset=lists/ipset-ru.txt",
                "--ipset=lists/ipset-dns.txt",
                "--ipset=lists/ipset-exclude.txt",
                "--out-range=-d8",
                "--payload=tls_client_hello",
                "--lua-desync=pass"
            ]
        };

        var rebuilt = PresetIndividual.RebuildSectionArguments(section, PresetGene.FromSection(section));

        Assert.Equal(section.RawArguments, rebuilt);
    }

    [Fact]
    public void SectionWithoutOptionalKeys_DoesNotGainThem()
    {
        var section = new ZapretSection
        {
            Name = "Все сайты",
            HostListPaths = ["lists/general.txt"],
            InlineDomains = [],
            IpSetPaths = [],
            DesyncRecipes = ["multisplit:pos=1"],
            RawArguments = ["--name=Все сайты", "--hostlist=lists/general.txt", "--lua-desync=multisplit:pos=1"]
        };

        var rebuilt = PresetIndividual.RebuildSectionArguments(section, PresetGene.FromSection(section));

        Assert.Equal(section.RawArguments, rebuilt);
    }

    [Fact]
    public void RepeatsMutation_ReachTheCommandLine()
    {
        var section = new ZapretSection
        {
            Name = "youtube",
            HostListPaths = [],
            InlineDomains = [],
            IpSetPaths = [],
            DesyncRecipes = ["fake:blob=tls_google:repeats=4", "multisplit:pos=1"],
            RawArguments = ["--name=youtube", "--filter-tcp=443", "--out-range=-d8", "--lua-desync=fake:blob=tls_google:repeats=4", "--lua-desync=multisplit:pos=1"]
        };
        var gene = PresetGene.FromSection(section);

        // Ищем мутацию, изменившую повторы: она обязана быть видна в командной строке.
        PresetGene? changed = null;
        for (int i = 0; i < 200 && changed is null; i++)
        {
            var candidate = gene.Mutate(GenePool.Unchecked(), new Random(i));
            if (!candidate.DesyncSteps.SequenceEqual(gene.DesyncSteps) && candidate.DesyncSteps.Any(s => s.Contains("repeats=") && !gene.DesyncSteps.Contains(s)))
                changed = candidate;
        }

        Assert.NotNull(changed);
        var rebuilt = PresetIndividual.RebuildSectionArguments(section, changed!);
        Assert.Contains(rebuilt, arg => arg.StartsWith("--lua-desync=fake:blob=tls_google:repeats=") && arg != "--lua-desync=fake:blob=tls_google:repeats=4");
    }

    [Fact]
    public void SameSignature_SameCommandLine()
    {
        var section = new ZapretSection
        {
            Name = "youtube",
            HostListPaths = [],
            InlineDomains = [],
            IpSetPaths = [],
            DesyncRecipes = ["fake:blob=tls_google:repeats=4", "multisplit:pos=1:seqovl=568"],
            RawArguments = ["--name=youtube", "--filter-tcp=443", "--out-range=-d8", "--lua-desync=fake:blob=tls_google:repeats=4", "--lua-desync=multisplit:pos=1:seqovl=568"]
        };
        var gene = PresetGene.FromSection(section);
        var pool = GenePool.Unchecked();
        var seen = new Dictionary<string, List<string>>();

        for (int i = 0; i < 500; i++)
        {
            var mutated = gene.Mutate(pool, new Random(i));
            var line = PresetIndividual.RebuildSectionArguments(section, mutated);

            if (seen.TryGetValue(mutated.GetSignature(), out var previous))
                Assert.Equal(previous, line); // одна сигнатура — одна командная строка
            else
                seen[mutated.GetSignature()] = line;
        }

        Assert.True(seen.Count > 1, "мутации должны давать разные геномы");
    }

    private static string Describe(IReadOnlyList<string> expected, IReadOnlyList<string> actual)
    {
        int at = 0;
        while (at < Math.Min(expected.Count, actual.Count) && expected[at] == actual[at])
            at++;

        return $"первое расхождение в аргументе {at}:" + Environment.NewLine
            + "  было:  " + (at < expected.Count ? expected[at] : "<конец>") + Environment.NewLine
            + "  стало: " + (at < actual.Count ? actual[at] : "<конец>");
    }
}
