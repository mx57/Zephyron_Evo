using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;

namespace Zephyron.Gui;

/// <summary>
/// Сторож WARP: встроенный WARP перестал отвечать — следующий способ подключения (<see cref="Warp.Ways"/>)
/// и перезапуск одного движка aether.
/// </summary>
/// <remarks>
/// <para>
/// Отчёт 13.12: провайдер резал узел HTTP/2 по умолчанию, WARP молчал минутами, а с ним — всё, что шло
/// через VPN. Сторож выхода (надзор) меряет WARP каждые полминуты и пишет промахи в
/// <see cref="ServerHealthCache"/>; здесь только решается, когда сменить способ.
/// </para>
/// <para>
/// Смена — после трёх промахов подряд, случившихся уже на нынешнем способе, не чаще раза в три минуты
/// и не больше круга способов за полчаса: если не помог ни один, крутить дальше бессмысленно.
/// Исполняется запиской (<see cref="AetherRestartNote"/>) — перезапускается один движок aether,
/// со сменой способа перестраивается только он. Только встроенный WARP: свой файл WireGuard
/// способов не имеет.
/// </para>
/// <para>
/// 21.12 — два уточнения для сетей, режущих отдельные транспорты. Кандидат выбирается по памяти
/// исходов (<see cref="WarpWayMemory"/>): недавно падавшие способы обходятся, пока есть живые,
/// — прямой WireGuard и классический WARP-in-WARP в сетях с порезкой UDP мертвы, и перебор
/// не должен тратить на них круг за кругом. А пауза между сменами растёт для долгих режимов
/// скана (thorough/verified/ironclad): смена до конца скана роняла бы способ, который ещё
/// поднимался бы.
/// </para>
/// </remarks>
internal static class WarpWatch
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    /// <summary>Как часто успех обновляет память: живой способ и через час остаётся «недавно отвечавшим».</summary>
    private static readonly TimeSpan Refresh = TimeSpan.FromMinutes(15);

    /// <summary>Промахов подряд на одном способе до смены.</summary>
    internal const int Misses = 3;

    private static bool _started;
    private static bool _switched;
    private static DateTimeOffset _lastSwitch = DateTimeOffset.MinValue;
    private static readonly Queue<DateTimeOffset> Switches = new();

    /// <summary>Исходы, уже записанные в память: писать файл на каждый удачный круг незачем.</summary>
    private static readonly Dictionary<int, (bool Outcome, DateTimeOffset At)> Recorded = new();

    public static void Start()
    {
        if (_started)
            return;

        _started = true;
        _ = Task.Run(RunAsync);
    }

    private static async Task RunAsync()
    {
        while (true)
        {
            await Task.Delay(Every).ConfigureAwait(false);

            try
            {
                Round();
            }
            catch (Exception ex)
            {
                Journal.Write("WARP", "сторож WARP не смог проверить: " + ex.GetBaseException().Message);
            }
        }
    }

    private static void Round()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (!EngineControl.IsRunning || !settings.WarpEnabled || !settings.NeedsProxy || Warp.FileServer() is not null)
            return;

        var health = ServerHealthCache.Load().Find(Warp.MasqueTag);

        if (health is null)
            return;

        var way = Warp.ReadWay();

        if (health.Success)
        {
            // Ответил — способ жив: без записи успех протух бы в памяти за пару часов,
            // и порядок кандидатов потерял бы «недавно отвечавшего» (обновление — раз в четверть часа).
            Remember(way, success: true);

            if (_switched)
                Journal.Write("WARP", $"WARP снова отвечает — способ подключения {way + 1} из {Warp.Ways.Count} ({Warp.DescribeWay(way)}).");

            _switched = false;
            return;
        }

        if (!Due(health, DateTimeOffset.Now, _lastSwitch, Switches, Pause(settings)) || !PhysicalNetwork.Up())
            return;

        var stats = WarpWayMemory.Load();
        int next = WarpWayMemory.NextCandidate(way, settings.AetherCarrierMode, stats, DateTimeOffset.Now);
        Warp.WriteWay(next);
        Remember(way, success: false);

        _lastSwitch = DateTimeOffset.Now;
        Switches.Enqueue(_lastSwitch);
        _switched = true;

        // Оба UDP-транспорта падали при живых TCP — прямой UDP, похоже, режется; скажем это
        // прямо: на такой сети WireGuard и классический gool не поднимутся в принципе.
        var udp = WarpWayMemory.LooksUdpBlocked(stats, DateTimeOffset.Now)
            ? " — похоже, прямой UDP режется: WireGuard и классический gool не поднимутся"
            : string.Empty;

        Journal.Write("WARP", $"WARP не отвечает ({health.Failures} проверок подряд) — пробую другой способ подключения: "
            + $"{next + 1} из {Warp.Ways.Count} ({Warp.DescribeWay(next)}).{udp}");

        // Перезапускается один движок aether — запиской надзору: туннель sing-box
        // и десинк живут своей жизнью, и их соединения рвать незачем. Прежде
        // перезапускались все движки разом — отчёт 13.12 и был про цену этого.
        if (App.Exiting || !EngineControl.IsRunning)
            return;

        AetherRestartNote.Write($"WARP не отвечал ({health.Failures} проверок подряд) — способ {Warp.DescribeWay(next)}");
    }

    /// <summary>
    /// Пора ли менять способ: <see cref="Misses"/> промахов подряд, и все — после прошлой смены
    /// (проверка после неё и столько же промахов позади), пауза <see cref="Gap"/> и не больше круга за полчаса.
    /// </summary>
    /// <param name="gap">Пауза после смены; по умолчанию — <see cref="Gap"/>, для долгих сканов — больше (<see cref="Pause"/>).</param>
    internal static bool Due(ServerHealth health, DateTimeOffset now, DateTimeOffset lastSwitch, Queue<DateTimeOffset> switches, TimeSpan? gap = null)
    {
        var pause = gap ?? Gap;

        while (switches.Count > 0 && now - switches.Peek() > Window)
            switches.Dequeue();

        if (health.Success || health.Failures < Misses || now - lastSwitch < pause || switches.Count >= Warp.Ways.Count)
            return false;

        // Промахи, накопленные прежним способом, новому не в счёт.
        var recent = health.RecentAt.Count >= Misses ? health.RecentAt[^Misses] : health.CheckedAt;
        return recent > lastSwitch;
    }

    /// <summary>
    /// Пауза между сменами: скан thorough/verified/ironclad сам длится минуты, и смена
    /// транспорта до конца скана роняла бы способ, который ещё поднимался бы. Turbo и
    /// balanced — как всегда, три минуты.
    /// </summary>
    internal static TimeSpan Pause(AppSettings settings) =>
        settings.AetherScanMode?.Trim().ToLowerInvariant() switch
        {
            "thorough" => TimeSpan.FromMinutes(5),
            "verified" => TimeSpan.FromMinutes(7),
            "ironclad" => TimeSpan.FromMinutes(10),
            _ => Gap,
        };

    /// <summary>
    /// Записать исход способа в память транспортов: провал — сразу, успех — не чаще раза в
    /// <see cref="Refresh"/>, чтобы живой способ не протух в памяти, а файл не писался каждый круг.
    /// </summary>
    private static void Remember(int way, bool success)
    {
        var now = DateTimeOffset.Now;

        if (Recorded.TryGetValue(way, out var known) && known.Outcome == success && (!success || now - known.At < Refresh))
            return;

        Recorded[way] = (success, now);
        WarpWayMemory.Record(way, success);
    }
}
