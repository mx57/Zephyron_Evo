using System.Security.Cryptography;
using System.Text;
using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;

namespace Zephyron.Supervisor.Evolution;

/// <summary>
/// Когда одна особь лучше другой — с запасом на шум замера, — и ключ контекста
/// для кэша геномов.
/// </summary>
/// <remarks>
/// Прежде лучшая особь выбиралась по трём признакам подряд: пробитые хосты, пинг,
/// фитнес, — и пинг сравнивался в точности. Пинг одной и той же особи от замера к
/// замеру гуляет на десятки миллисекунд (DNS, загрузка канала), и «победитель»
/// сменялся по этому гулу: в конце выдавался случайный сосед базы, а человек
/// читал это как «после эволюции лучше не стало» — и был прав.
/// </remarks>
public static class EvolutionComparison
{
    /// <summary>
    /// Прирост фитнеса меньше этого — шум: один таймаут среди восьми хостов
    /// стоит около 0,07 балла, и это в пределах одного замера.
    /// </summary>
    public const double ScoreMargin = 0.02;

    /// <summary>
    /// Особь <paramref name="a"/> лучше <paramref name="b"/>: больше пробитых хостов;
    /// при равенстве — фитнес выше с запасом.
    /// </summary>
    /// <remarks>
    /// Пинг отдельным признаком не служит: он уже входит в фитнес (с весом 0,10), а сам по
    /// себе гуляет на десятки миллисекунд от замера к замеру — DNS, загрузка канала, чужие
    /// потоки. Заметно сдвинуть фитнес он может, лишь изменившись на сотни миллисекунд,
    /// и это уже не шум.
    /// </remarks>
    public static bool IsBetter(PresetIndividual a, PresetIndividual b)
    {
        if (!a.HasValidFitness)
            return false;

        if (!b.HasValidFitness)
            return true;

        if (a.ProbesPassed != b.ProbesPassed)
            return a.ProbesPassed > b.ProbesPassed;

        return a.FitnessScore > b.FitnessScore + ScoreMargin;
    }

    /// <summary>
    /// Ключ контекста замера: шаблон без генов, целевые хосты, профиль, таймаут, канарейка
    /// и режим оценки (со скоростью потока или без).
    /// </summary>
    /// <remarks>
    /// Оценка генома имеет смысл только в этом контексте. Прежде кэш знал один геном,
    /// и оценка с другого пресета или другого набора хостов уходила как готовая.
    /// Оценка без скорости считается по другой шкале (вес скорости поделён между
    /// остальными компонентами), и оценка со скоростью не может за неё сойти.
    /// </remarks>
    public static string ContextKey(ZapretPreset template, EvolutionSettings settings)
    {
        var text = new StringBuilder();

        foreach (var argument in template.GlobalArguments)
            text.Append(argument).Append('\n');

        foreach (var section in template.Sections)
        {
            foreach (var argument in section.RawArguments)
                text.Append(argument).Append('\n');
        }

        text.Append("hosts:").AppendJoin(',', settings.TargetHosts.OrderBy(h => h, StringComparer.OrdinalIgnoreCase)).Append('\n');
        text.Append("profile:").Append((int)settings.OptimizationProfile).Append('\n');
        text.Append("timeout:").Append(settings.ProbeTimeoutSeconds).Append('\n');
        text.Append("canary:").AppendJoin(',', settings.CanaryHosts.OrderBy(h => h, StringComparer.OrdinalIgnoreCase)).Append('\n');
        text.Append("throughput:").Append(settings.SkipThroughputProbe ? "off" : "on").Append('\n');

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }
}
