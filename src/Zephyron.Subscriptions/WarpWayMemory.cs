using System.Globalization;
using System.Text;
using System.Text.Json;
using Zephyron.Core;

namespace Zephyron.Subscriptions;

/// <summary>Как способ подключения WARP чувствовал себя в стороже: счёт и время последних исходов.</summary>
public sealed record WarpWayStat(
    int Way,
    int Successes,
    int Failures,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastFailAt);

/// <summary>
/// Память сторожа WARP об исходах транспортов (<c>runtime\warp-ways.json</c>).
/// </summary>
/// <remarks>
/// <para>
/// Лестница <see cref="Warp.Ways"/> перебирается по кругу, и в сетях, где
/// прямой WireGuard или QUIC резаны, сторож тратит круг за кругом на
/// заведомо мёртвые способы. Память хранит по способу время последнего
/// успеха и последнего провала и переставляет кандидатов: недавно
/// отвечавшие идут вперёд, недавно падавшие — в конец, пока не истечёт
/// <see cref="Cooldown"/>. В сетях РФ это быстро выводит перебор на
/// TCP-транспорты (MASQUE/gool/mim поверх HTTP/2) и не возвращает его к
/// UDP-способам каждый круг.
/// </para>
/// <para>
/// Провал — смена способа сторожем (три промаха подряд), успех — ответившее
/// соединение выхода. Файл пишется атомарно; мусор в нём читается как пустая
/// память, и перебор возвращается к прежнему кругу, ничего не ломая.
/// </para>
/// </remarks>
public static class WarpWayMemory
{
    public static string DefaultPath => Path.Combine("runtime", "warp-ways.json");

    /// <summary>
    /// Окно памяти: способ с провалом моложе этого срока обходим, если есть
    /// кандидаты без свежего провала. Намного дольше круга сторожа (полчаса):
    /// «мёртвые» способы перепроверяются, но не каждый круг.
    /// </summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromHours(2);

    /// <summary>Номер классического WARP-in-WARP в <see cref="Warp.Ways"/>: как и WireGuard, требует прямого UDP.</summary>
    public static int GoolClassicWay { get; } = Warp.Ways.ToList().IndexOf(Warp.AetherProfile.GoolClassic);

    /// <summary>
    /// Способы, которым нужен прямой UDP до края Cloudflare: QUIC-транспорта (HTTP/3)
    /// и WireGuard. На сетях с порезкой UDP (<see cref="LooksUdpBlocked"/>) они не
    /// поднимутся вовсе — их и отодвигает пробник перед сменой способа.
    /// </summary>
    public static IReadOnlyList<int> UdpWays { get; } =
        Enumerable.Range(0, Warp.Ways.Count)
            .Where(way => Warp.Ways[way] is Warp.AetherProfile.MasqueH3 or Warp.AetherProfile.WireGuard
                or Warp.AetherProfile.GoolH3 or Warp.AetherProfile.GoolClassic or Warp.AetherProfile.MimH3)
            .ToList();

    /// <summary>
    /// Способы, чьё внешнее соединение идёт по TCP (HTTP/2): MASQUE, gool и
    /// MASQUE-in-MASQUE на H2. Обратный случай пробника — живой UDP при мёртвом
    /// TCP — отодвигает уже их.
    /// </summary>
    public static IReadOnlyList<int> TcpWays { get; } =
        Enumerable.Range(0, Warp.Ways.Count)
            .Where(way => Warp.Ways[way] is Warp.AetherProfile.MasqueH2 or Warp.AetherProfile.GoolH2 or Warp.AetherProfile.MimH2)
            .ToList();

    /// <summary>
    /// Какие способы отодвинуть по вердикту пробника UDP: молчащий UDP при живом
    /// TCP — признак порезки UDP, в конец уходят QUIC и WireGuard; живой UDP при
    /// мёртвом TCP — наоборот, HTTP/2. Оба живы или оба мертвы — пробник ничего
    /// не подсказывает, перебор решает сам (возвращается пустой список).
    /// </summary>
    /// <remarks>
    /// Возврат — не запрет, а запись провала в память: способы уйдут в конец
    /// очереди на <see cref="Cooldown"/>, а не исчезнут из круга.
    /// </remarks>
    public static IReadOnlyList<int> WaysDelayedByProbe(bool udpAlive, bool? tcpAlive)
    {
        if (!udpAlive && tcpAlive == true)
            return UdpWays;

        if (udpAlive && tcpAlive == false)
            return TcpWays;

        return [];
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed record FileShape(IReadOnlyList<WarpWayStat> Stats);

    /// <summary>Память из файла; нет файла или мусор — пустая, перебор как прежде.</summary>
    public static IReadOnlyList<WarpWayStat> Load(string? path = null)
    {
        try
        {
            var file = Path.GetFullPath(path ?? DefaultPath);

            if (!File.Exists(file))
                return [];

            using var document = JsonDocument.Parse(File.ReadAllText(file));

            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("Stats", out var list)
                || list.ValueKind != JsonValueKind.Array)
                return [];

            var stats = new List<WarpWayStat>();

            foreach (var item in list.EnumerateArray())
            {
                if (!item.TryGetProperty("Way", out var wayValue)
                    || wayValue.ValueKind != JsonValueKind.Number
                    || !wayValue.TryGetInt32(out var way)
                    || way < 0 || way >= Warp.Ways.Count)
                    continue;

                stats.Add(new WarpWayStat(
                    way,
                    Count(item, "Successes"),
                    Count(item, "Failures"),
                    Date(item, "LastSuccessAt"),
                    Date(item, "LastFailAt")));
            }

            return stats;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>Записать исход способа (успех — выход ответил, провал — сторож сменил способ); файл атомарный.</summary>
    public static void Record(int way, bool success, string? path = null, DateTimeOffset? at = null)
    {
        if (way < 0 || way >= Warp.Ways.Count)
            return;

        var file = Path.GetFullPath(path ?? DefaultPath);
        var current = Load(path);
        var mine = current.FirstOrDefault(stat => stat.Way == way);
        var when = at ?? DateTimeOffset.Now;

        var updated = new WarpWayStat(
            way,
            (mine?.Successes ?? 0) + (success ? 1 : 0),
            (mine?.Failures ?? 0) + (success ? 0 : 1),
            success ? when : mine?.LastSuccessAt,
            success ? mine?.LastFailAt : when);

        var all = current.Where(stat => stat.Way != way).Append(updated).OrderBy(stat => stat.Way).ToList();

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        AtomicFile.WriteAllText(file, JsonSerializer.Serialize(new FileShape(all), JsonOptions), new UTF8Encoding(false));
    }

    /// <summary>Способ недавно отвечал: успех свежее провала и моложе <see cref="Cooldown"/>.</summary>
    public static bool IsGood(WarpWayStat? stat, DateTimeOffset now) =>
        stat is { LastSuccessAt: { } success } && now - success <= Cooldown
        && (stat.LastFailAt is not { } fail || fail < success);

    /// <summary>Способ недавно падал: провал свежее успеха и моложе <see cref="Cooldown"/>.</summary>
    public static bool IsBad(WarpWayStat? stat, DateTimeOffset now) =>
        stat is { LastFailAt: { } fail } && now - fail <= Cooldown
        && (stat.LastSuccessAt is not { } success || success < fail);

    /// <summary>
    /// Порядок перебора: недавно отвечавшие вперёд (свежий успех — раньше),
    /// недавно падавшие в конец (свежий провал — позже), прочие по номеру.
    /// </summary>
    public static IReadOnlyList<int> Order(IReadOnlyList<int> allowed, IReadOnlyList<WarpWayStat> stats, DateTimeOffset now)
    {
        var map = stats.GroupBy(stat => stat.Way).ToDictionary(group => group.Key, group => group.First());

        WarpWayStat? Stat(int way) => map.GetValueOrDefault(way);

        return allowed
            .OrderBy(way => IsGood(Stat(way), now) ? 0 : IsBad(Stat(way), now) ? 2 : 1)
            .ThenByDescending(way => Stat(way)?.LastSuccessAt ?? DateTimeOffset.MinValue)
            .ThenBy(way => Stat(way)?.LastFailAt ?? DateTimeOffset.MaxValue)
            .ToList();
    }

    /// <summary>
    /// Следующий способ с учётом памяти: круг по порядку <see cref="Order"/>; без
    /// памяти — в точности <see cref="Warp.NextWay"/> (файла нет — поведение прежнее).
    /// Нынешний способ недавно падал, а за ним в круге стоят такие же мёртвые
    /// (пробник отодвигает их пачкой) — кандидат перепрыгивает к первому живому
    /// или нейтральному; мёртвые все — круг идёт как прежде.
    /// </summary>
    public static int NextCandidate(int way, string? mode, IReadOnlyList<WarpWayStat> stats, DateTimeOffset now)
    {
        var allowed = Warp.WaysFor(mode);

        if (allowed.Count == 0)
            return way;

        if (allowed.Count == 1)
            return allowed[0];

        // IndexOf есть у списка, а не у IReadOnlyList — порядок и так собран List'ом.
        var ordered = Order(allowed, stats, now).ToList();
        var position = ordered.IndexOf(way);

        // Текущий способ не входит в круг (несовместим с носителем) — прежний порядок.
        if (position < 0)
            return Warp.NextWay(way, mode);

        var map = stats.GroupBy(stat => stat.Way).ToDictionary(group => group.Key, group => group.First());

        // Мёртвый способ отодвинут в конец, но за ним в круге могут стоять такие же
        // мёртвые: с мёртвого — к первому не-мёртвому кандидату, «QUIC мёртв —
        // начинать с TCP-транспортов». Живых нет — перепроверять мёртвых по кругу.
        if (IsBad(map.GetValueOrDefault(way), now))
        {
            for (int step = 1; step < ordered.Count; step++)
            {
                var candidate = ordered[(position + step) % ordered.Count];

                if (!IsBad(map.GetValueOrDefault(candidate), now))
                    return candidate;
            }
        }

        return ordered[(position + 1) % ordered.Count];
    }

    /// <summary>
    /// Похоже ли, что прямой UDP до Cloudflare в этой сети резан: оба UDP-способа
    /// (WireGuard и классический WARP-in-WARP) недавно падали, а какой-нибудь
    /// TCP-транспорт отвечал.
    /// </summary>
    /// <remarks>Подсказка для журнала: не запрет, а диагноз — решает всё равно перебор.</remarks>
    public static bool LooksUdpBlocked(IReadOnlyList<WarpWayStat> stats, DateTimeOffset now)
    {
        var map = stats.GroupBy(stat => stat.Way).ToDictionary(group => group.Key, group => group.First());

        if (!IsBad(map.GetValueOrDefault(Warp.WireGuardWay), now) || !IsBad(map.GetValueOrDefault(GoolClassicWay), now))
            return false;

        return Enumerable.Range(0, Warp.Ways.Count).Any(way =>
            Warp.Ways[way] is Warp.AetherProfile.MasqueH2 or Warp.AetherProfile.GoolH2 or Warp.AetherProfile.MimH2
            && IsGood(map.GetValueOrDefault(way), now));
    }

    private static int Count(JsonElement parent, string name)
    {
        if (parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var parsed) && parsed > 0)
            return parsed;

        return 0;
    }

    private static DateTimeOffset? Date(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;

        return DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
    }
}
