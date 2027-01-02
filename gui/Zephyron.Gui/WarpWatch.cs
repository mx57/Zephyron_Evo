using System.IO;
using System.Net.Sockets;
using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;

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
/// <para>
/// 22.12 — перед самой сменой сторож спрашивает пробник прямого UDP
/// (<see cref="AetherUdpProbe"/>): «UDP молчит, TCP жив» — вердикт порезки UDP, и
/// QUIC-/WireGuard-способы уходят в конец очереди сразу, а не после трёх промахов
/// на каждом. Эвристика «QUIC мёртв — начинать с TCP-транспортов» из банка идей.
/// </para>
/// <para>
/// 02.01 — способ, который с нынешней настройкой заведомо не поднимется (прямой
/// WireGuard вместе с политикой стран выхода — дефект Aether v2.5.0, живая проверка
/// 31.12), идёт в переборе последним (<see cref="Unavailable"/>): прежде на него
/// тратились три промаха и пауза в каждом круге.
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

    private static DateTimeOffset _sessionStart;
    private static bool _started;
    private static bool _switched;
    private static DateTimeOffset _lastSwitch = DateTimeOffset.MinValue;
    private static readonly Queue<DateTimeOffset> Switches = new();

    /// <summary>Момент последнего пробника: сеть трогается не чаще раза в 15 минут — вердикт живёт в памяти два часа.</summary>
    private static DateTimeOffset _probedAt = DateTimeOffset.MinValue;

    /// <summary>Как часто пробник трогает сеть при смене способа.</summary>
    private static readonly TimeSpan ProbeEvery = TimeSpan.FromMinutes(15);

    /// <summary>Исходы, уже записанные в память: писать файл на каждый удачный круг незачем.</summary>
    private static readonly Dictionary<(string Path, int Way), (bool Outcome, DateTimeOffset At)> Recorded = new();

    /// <summary>Защищает <see cref="Recorded"/> и <see cref="_probedAt"/>: сторож идёт в фоне, сброс — из окна.</summary>
    private static readonly object RecordLock = new();

    public static void Start()
    {
        if (_started)
            return;

        _started = true;
        _sessionStart = DateTimeOffset.UtcNow;
        _ = Task.Run(RunAsync);
    }

    private static async Task RunAsync()
    {
        while (true)
        {
            await Task.Delay(Every).ConfigureAwait(false);

            try
            {
                await Round().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Journal.Write("WARP", "сторож WARP не смог проверить: " + ex.GetBaseException().Message);
            }
        }
    }

    private static async Task Round()
    {
        var settings = AppSettings.Load(AppSettings.DefaultPath);

        if (App.Exiting || !EngineControl.IsRunning || settings.ExitCheckSeconds <= 0 || !settings.WarpEnabled || !settings.NeedsProxy || Warp.FileServer() is not null)
            return;

        var health = ServerHealthCache.Load().Find(Warp.MasqueTag);

        if (health is null || health.CheckedAt <= _sessionStart)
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

        var now = DateTimeOffset.Now;

        if (!Due(health, now, _lastSwitch, Switches, _sessionStart, settings.ExitCheckSeconds, Pause(settings)) || !PhysicalNetwork.Up())
            return;

        // Провал текущего способа — до выбора следующего: иначе NextCandidate
        // видит его нейтральным и берёт соседа по кругу вместо живого способа.
        Remember(way, success: false, at: now);

        // Прежде чем менять способ — пробник прямого UDP. «UDP мёртв, TCP жив» —
        // вердикт порезки UDP: QUIC и WireGuard здесь не поднимутся, и начинать
        // надо с TCP-транспортов, а не тратить по три промаха на каждый мёртвый.
        await ProbeBeforeSwitchAsync(now).ConfigureAwait(false);

        if (App.Exiting || !EngineControl.IsRunning)
            return;

        var stats = WarpWayMemory.Load();
        var next = PlanNext(way, settings.AetherCarrierMode, stats, now, settings.AetherExitLoc);
        Warp.WriteWay(next);

        _lastSwitch = now;
        Switches.Enqueue(_lastSwitch);
        _switched = true;

        // Оба UDP-транспорта падали при живых TCP — прямой UDP, похоже, режется; скажем это
        // прямо: на такой сети WireGuard и классический gool не поднимутся в принципе.
        var udp = WarpWayMemory.LooksUdpBlocked(stats, now)
            ? " — похоже, прямой UDP режется: WireGuard и классический gool не поднимутся"
            : string.Empty;

        // Прямой WireGuard с политикой стран выхода в aether v2.5.0 не поднимается (живая
        // проверка 31.12): в переборе он идёт последним, и почему — сказано здесь.
        var wg = Unavailable(settings.AetherExitLoc).Count > 0 && next != Warp.WireGuardWay
            ? " Прямой WireGuard с политикой стран выхода в этой версии aether не поднимается — способ оставлен напоследок."
            : string.Empty;

        Journal.Write("WARP", $"WARP не отвечает ({health.Failures} проверок подряд) — пробую другой способ подключения: "
            + $"{next + 1} из {Warp.Ways.Count} ({Warp.DescribeWay(next)}).{udp}{wg}");

        // Перезапускается один движок aether — запиской надзору: туннель sing-box
        // и десинк живут своей жизнью, и их соединения рвать незачем. Прежде
        // перезапускались все движки разом — отчёт 13.12 и был про цену этого.
        if (App.Exiting || !EngineControl.IsRunning)
            return;

        AetherRestartNote.Write($"WARP не отвечал ({health.Failures} проверок подряд) — способ {Warp.DescribeWay(next)}");
    }

    /// <summary>
    /// Пробник прямого UDP перед сменой способа: молчащий UDP при живом TCP
    /// записывает провал всем QUIC-/WireGuard-способам (они уйдут в конец очереди
    /// на два часа), живой UDP при мёртвом TCP — наоборот, HTTP/2. Оба живы или
    /// оба мертвы — подсказки нет, перебор идёт как шёл.
    /// </summary>
    private static async Task ProbeBeforeSwitchAsync(DateTimeOffset now)
    {
        lock (RecordLock)
        {
            if (now - _probedAt < ProbeEvery)
                return;

            // Отмечаем до пробы: не смог спросить — следующая попытка не раньше чем
            // через четверть часа, а не на каждой смене способа.
            _probedAt = now;
        }

        AetherUdpProbeResult result;

        try
        {
            result = await AetherUdpProbe.CheckAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException or TimeoutException or System.IO.IOException)
        {
            // Сеть не ответила пробнику — это не приговор способам, просто нет подсказки.
            return;
        }

        var delayed = WarpWayMemory.WaysDelayedByProbe(result.UdpAlive, result.TcpAlive);

        if (delayed.Count == 0)
            return;

        // Разом и с запоминанием в Recorded: провал текущего способа в этом же
        // раунде (тот же момент) второй раз не запишется.
        RememberAll(delayed, success: false, at: now);

        // Одной строкой в журнал — почему следующие кандидаты пойдут мимо живых
        // по вердикту способов: без неё порядок выглядел бы необъяснимым.
        Journal.Write("WARP", result.UdpAlive
            ? "пробник UDP: до краёв жив, а TCP не отвечает — HTTP/2-транспорта отодвинуты в конец очереди на два часа"
            : "пробник UDP: прямой UDP до краёв молчит при живом TCP — HTTP/3, WireGuard и классический gool отодвинуты в конец очереди на два часа");
    }

    /// <summary>
    /// Пора ли менять способ: <see cref="Misses"/> промахов подряд, и все — после прошлой смены
    /// (проверка после неё и столько же промахов позади), пауза <see cref="Gap"/> и не больше круга за полчаса.
    /// </summary>
    /// <param name="gap">Пауза после смены; по умолчанию — <see cref="Gap"/>, для долгих сканов — больше (<see cref="Pause"/>).</param>
    internal static bool Due(ServerHealth health, DateTimeOffset now, DateTimeOffset lastSwitch, Queue<DateTimeOffset> switches,
        DateTimeOffset sessionStart = default, int intervalSeconds = 30, TimeSpan? gap = null)
    {
        var pause = gap ?? Gap;

        while (switches.Count > 0 && now - switches.Peek() > Window)
            switches.Dequeue();

        if (health.Success || health.Failures < Misses || now - lastSwitch < pause || switches.Count >= Warp.Ways.Count)
            return false;

        // Промахи, накопленные прежним способом, новому не в счёт.
        if (intervalSeconds <= 0 || health.RecentAt.Count < Misses || health.Recent.Count < Misses
            || health.RecentAt[^1] != health.CheckedAt || health.CheckedAt > now)
            return false;

        var freshness = TimeSpan.FromSeconds(Math.Max(180, 2L * intervalSeconds + 60));
        var later = now;
        for (int i = 1; i <= Misses; i++)
        {
            var at = health.RecentAt[^i];
            if (health.Recent[^i] || at <= sessionStart || at <= lastSwitch
                || (i > 1 && at >= later) || later - at > freshness)
                return false;
            later = at;
        }
        return true;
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
    /// <summary>
    /// Способы, которые с этой настройкой заведомо не поднимутся: прямой WireGuard вместе
    /// с политикой стран выхода (<see cref="Warp.WireGuardWithExitLoc"/>). Не запрет —
    /// они уходят в конец очереди, пока есть кому ответить.
    /// </summary>
    internal static IReadOnlyList<int> Unavailable(string? exitLoc) =>
        Warp.WireGuardWithExitLoc(Warp.WireGuardWay, exitLoc) ? [Warp.WireGuardWay] : [];

    /// <summary>
    /// Строка меню транспортов: название способа и что о нём известно — «отвечает» или
    /// «молчит» по памяти сторожа (<see cref="WarpWayMemory.State"/>), а для заведомо
    /// нерабочего сочетания — предупреждение вместо состояния. Выбранный отмечен в конце.
    /// </summary>
    internal static string WayLabel(int way, bool current, string? state, bool unavailable)
    {
        var label = Warp.DescribeWay(way);

        if (unavailable)
            label += "  ⚠ с политикой стран выхода не поднимется";
        else if (!string.IsNullOrWhiteSpace(state))
            label += $"  · {state}";

        return current ? label + "  · выбран" : label;
    }

    /// <summary>Выбрать следующего способа по уже загруженной памяти (вынесено для проверки порядка).</summary>
    internal static int PlanNext(int way, string? mode, IReadOnlyList<WarpWayStat> stats, DateTimeOffset now, string? exitLoc = null) =>
        WarpWayMemory.NextCandidate(way, mode, stats, now, Unavailable(exitLoc));

    /// <summary>Сбросить кэш записанных исходов (кнопка «Стереть память транспортов»).</summary>
    internal static void ResetRecorded()
    {
        lock (RecordLock)
        {
            Recorded.Clear();
            _probedAt = DateTimeOffset.MinValue;
        }
    }

    private static void Remember(int way, bool success, DateTimeOffset? at = null) =>
        RememberAll([way], success, at);

    /// <summary>
    /// Записать исход нескольким способам разом, не повторяя уже записанное:
    /// успех — не чаще раза в <see cref="Refresh"/>, провал — только один раз
    /// на раунд (тот же момент времени; пробник и текущий способ делят его).
    /// </summary>
    internal static void RememberAll(IReadOnlyList<int> ways, bool success, DateTimeOffset? at = null, string? path = null)
    {
        var now = at ?? DateTimeOffset.Now;
        var file = Path.GetFullPath(path ?? WarpWayMemory.DefaultPath);

        lock (RecordLock)
        {
            var changed = new List<int>();

            foreach (int way in ways)
            {
                var key = (file, way);

                if (Recorded.TryGetValue(key, out var known) && known.Outcome == success
                    && (success ? now - known.At < Refresh : known.At == now))
                    continue;

                Recorded[key] = (success, now);
                changed.Add(way);
            }

            if (changed.Count == 0)
                return;

            WarpWayMemory.RecordMany(changed, success, path, now);
        }
    }
}
