using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;

namespace Zephyron.Supervisor.Evolution;

public enum DiffChangeKind
{
    Unchanged,
    Optimized,
    Pruned,
    FineTuned
}

/// <summary>
/// Запись сравнения отдельной секции пресета («Было / Стало»).
/// </summary>
public sealed record PresetDiffEntry
{
    public string SectionName { get; init; } = "";
    public string OldSteps { get; init; } = "";
    public string NewSteps { get; init; } = "";
    public DiffChangeKind Kind { get; init; } = DiffChangeKind.Unchanged;
    public string Explanation { get; init; } = "";
    public string StatusBadge { get; init; } = "";
    public string BadgeColorHex { get; init; } = "#888888";
}

/// <summary>
/// Анализирует и строит понятный для человека отчёт об оптимизациях пресета («Было / Стало»).
/// </summary>
public static class PresetDiffInspector
{
    /// <summary>Имя первого профиля пресета в отчёте — он лежит в голове файла и своего имени может не иметь.</summary>
    public const string HeadEntryName = "Первый профиль (голова файла)";

    public static IReadOnlyList<PresetDiffEntry> Inspect(ZapretPreset basePreset, PresetIndividual winner)
    {
        var entries = new List<PresetDiffEntry>();

        // Первый профиль пресета лежит в голове файла, до первого --new: отчёт начинается с него,
        // как и сам файл. Гена в геноме может не быть (особь без головы) — тогда профиль «сохранён».
        if (PresetIndividual.HeadSection(basePreset) is { } head)
        {
            var headGene = winner.Genes.TryGetValue(PresetIndividual.HeadKey, out var gene) ? gene : null;
            var headName = string.IsNullOrWhiteSpace(head.Name) ? HeadEntryName : $"{HeadEntryName}: {head.Name}";
            entries.Add(Describe(head, headName, headGene));
        }

        for (int i = 0; i < basePreset.Sections.Count; i++)
        {
            var section = basePreset.Sections[i];

            if (section.IsPassThrough)
                continue;

            var sectionGene = winner.Genes.TryGetValue(PresetIndividual.GeneKey(basePreset, i), out var gene) ? gene : null;
            entries.Add(Describe(section, section.Name, sectionGene));
        }

        return entries;
    }

    /// <summary>
    /// Запись «Было / Стало» для одного профиля: секции из тела файла или первого профиля из головы.
    /// </summary>
    /// <param name="winGene">Ген победителя; <c>null</c> — профиля нет в геноме, и он не менялся.</param>
    private static PresetDiffEntry Describe(ZapretSection section, string displayName, PresetGene? winGene)
    {
        var oldSteps = string.Join("; ", section.DesyncRecipes);
        if (string.IsNullOrWhiteSpace(oldSteps))
        {
            oldSteps = string.Join(" ", section.RawArguments.Where(a => a.StartsWith("--dpi-desync")));
        }

        var origGene = PresetGene.FromSection(section);
        string newSteps = winGene is null ? oldSteps : string.Join("; ", winGene.DesyncSteps);

        if (string.Equals(oldSteps, newSteps, StringComparison.OrdinalIgnoreCase))
        {
            var paramChanges = DescribeParameterChanges(origGene, winGene);
            if (paramChanges.Count > 0)
            {
                return new PresetDiffEntry
                {
                    SectionName = displayName,
                    OldSteps = oldSteps,
                    NewSteps = $"{newSteps} [{string.Join(", ", paramChanges)}]",
                    Kind = DiffChangeKind.FineTuned,
                    Explanation = $"Меметическая калибровка параметров секции: {string.Join(", ", paramChanges)}.",
                    StatusBadge = "Калибровка",
                    BadgeColorHex = "#FF9800"
                };
            }

            return new PresetDiffEntry
            {
                SectionName = displayName,
                OldSteps = oldSteps,
                NewSteps = newSteps,
                Kind = DiffChangeKind.Unchanged,
                Explanation = "Защищено Golden Seed: рабочая стратегия сохранена без изменений.",
                StatusBadge = "Сохранено",
                BadgeColorHex = "#9E9E9E"
            };
        }

        var (kind, explanation, badge, color) = AnalyzeDiff(section.Name, oldSteps, newSteps);
        return new PresetDiffEntry
        {
            SectionName = displayName,
            OldSteps = oldSteps,
            NewSteps = newSteps,
            Kind = kind,
            Explanation = explanation,
            StatusBadge = badge,
            BadgeColorHex = color
        };
    }

    private static (DiffChangeKind Kind, string Explanation, string Badge, string Color) AnalyzeDiff(
        string sectionName, string oldSteps, string newSteps)
    {
        // Проверяем геномный прунинг
        if (oldSteps.Contains(":tcp_md5", StringComparison.OrdinalIgnoreCase) &&
            !newSteps.Contains(":tcp_md5", StringComparison.OrdinalIgnoreCase))
        {
            return (DiffChangeKind.Pruned, "Genomic Pruning: удалён устаревший флаг :tcp_md5, снижена нагрузка на WinDivert.", "Очищено", "#2196F3");
        }

        // Проверяем смещение SNI
        if (newSteps.Contains("sniext+1", StringComparison.OrdinalIgnoreCase) &&
            !oldSteps.Contains("sniext+1", StringComparison.OrdinalIgnoreCase))
        {
            return (DiffChangeKind.Optimized, "Смещение сплита оптимизировано на pos=sniext+1 под сигнатуру фильтрации ТСПУ.", "Оптимизировано", "#4CAF50");
        }

        // Проверяем seqovl
        if (newSteps.Contains("seqovl=", StringComparison.OrdinalIgnoreCase) &&
            !oldSteps.Contains("seqovl=", StringComparison.OrdinalIgnoreCase))
        {
            return (DiffChangeKind.Optimized, "Внедрено перекрытие пакетов seqovl для обхода глубокой инспекции буфера ТСПУ.", "Оптимизировано", "#4CAF50");
        }

        // Проверяем fake payload
        if (newSteps.Contains("blob=", StringComparison.OrdinalIgnoreCase) &&
            !oldSteps.Contains("blob=", StringComparison.OrdinalIgnoreCase))
        {
            return (DiffChangeKind.Optimized, "Обновлен профиль фальшивого пакета (TLS blob) для целевого сервиса.", "Оптимизировано", "#4CAF50");
        }

        // Проверяем укорочение шагов
        if (newSteps.Length < oldSteps.Length && oldSteps.Split(';').Length > newSteps.Split(';').Length)
        {
            return (DiffChangeKind.Pruned, "Genomic Pruning: удалены избыточные дублирующие шаги без потери проходимости.", "Редукция", "#2196F3");
        }

        return (DiffChangeKind.FineTuned, "Адаптивная мутация параметров десинхронизации под текущий канал.", "Адаптация", "#FF9800");
    }

    private static List<string> DescribeParameterChanges(PresetGene? orig, PresetGene? win)
    {
        var changes = new List<string>();
        if (orig is null || win is null)
            return changes;

        if (!string.Equals(orig.OutRange, win.OutRange, StringComparison.OrdinalIgnoreCase))
            changes.Add($"out-range: {orig.OutRange} → {win.OutRange}");
        if (!string.Equals(orig.TcpPorts, win.TcpPorts, StringComparison.OrdinalIgnoreCase))
            changes.Add($"tcp: {orig.TcpPorts ?? "нет"} → {win.TcpPorts ?? "нет"}");
        if (!string.Equals(orig.UdpPorts, win.UdpPorts, StringComparison.OrdinalIgnoreCase))
            changes.Add($"udp: {orig.UdpPorts ?? "нет"} → {win.UdpPorts ?? "нет"}");

        return changes;
    }
}
