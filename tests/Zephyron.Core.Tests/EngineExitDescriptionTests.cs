using Zephyron.Supervisor;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// «Процесс исчез» объясняет, чем кончился движок: код выхода, время жизни и
/// последние строки его вывода. Журнал самого движка в окно не выведен, и без
/// этих слов строка ничего не говорила (отчёт 02.01: aether гас каждые десять секунд).
/// </summary>
public sealed class EngineExitDescriptionTests
{
    [Fact]
    public void Code_lifetime_and_last_lines_are_named()
    {
        var said = SupervisedService.DescribeExit(
            1,
            TimeSpan.FromSeconds(12.4),
            ["[.. INFO aether] Aether v2.5.0", "noise", "Error: api: registration: io: Connection refused (os error 111)"]);

        Assert.Equal(
            " (код выхода 1, прожил 12 с; последние строки движка: «[.. INFO aether] Aether v2.5.0» | «noise» | «Error: api: registration: io: Connection refused (os error 111)»)",
            said);
    }

    [Fact]
    public void ProcessThatSaidNothingIsNamedSo()
    {
        var said = SupervisedService.DescribeExit(101, TimeSpan.FromSeconds(0.3), []);

        Assert.Contains("код выхода 101", said);
        Assert.Contains("прожил меньше секунды", said);
        Assert.Contains("не написав ни одной строки", said);
    }

    [Fact]
    public void BlankLinesAreNotLines()
    {
        var said = SupervisedService.DescribeExit(1, null, ["", "   "]);

        Assert.Contains("код выхода 1", said);
        Assert.DoesNotContain("прожил", said);
        Assert.Contains("не написав ни одной строки", said);
    }

    [Fact]
    public void OnlyThreeLinesAreQuotedAndALongOneIsCutShort()
    {
        var longLine = new string('x', 400);

        var said = SupervisedService.DescribeExit(1, TimeSpan.FromSeconds(5), ["1", "2", "3", "4", "5"]);

        Assert.Contains("«1» | «2» | «3»", said);
        Assert.DoesNotContain("«4»", said);

        said = SupervisedService.DescribeExit(1, TimeSpan.FromSeconds(5), [longLine]);

        Assert.Contains(new string('x', 160) + "…»", said);
        Assert.DoesNotContain(new string('x', 161), said);
    }

    /// <summary>Снимок окна выкладывают в обсуждения — ключей серверов в нём быть не должно.</summary>
    [Fact]
    public void ServerKeysDoNotReachTheJournal()
    {
        var said = SupervisedService.DescribeExit(1, TimeSpan.FromSeconds(3),
            ["upstream socks5://user:3f9a1c7e2b8d@127.0.0.1:9128: Connection refused"]);

        Assert.DoesNotContain("3f9a1c7e2b8d", said);
    }
}
