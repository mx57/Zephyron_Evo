using System.IO;
using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>Сторож WARP меняет способ подключения только по промахам нынешнего способа (отчёт 13.12).</summary>
public sealed class WarpWatchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 22, 0, 0, TimeSpan.FromHours(3));

    private static ServerHealth Misses(int count, TimeSpan every) => new()
    {
        Tag = Warp.MasqueTag,
        Success = false,
        CheckedAt = Now,
        Failures = count,
        Recent = Enumerable.Repeat(false, count).ToList(),
        RecentAt = Enumerable.Range(0, count).Select(i => Now - every * (count - 1 - i)).ToList(),
    };

    [Fact]
    public void StaleOrIncompleteHistoryCannotRestartTheTunnel()
    {
        var h = Misses(3, TimeSpan.FromSeconds(30));
        Assert.False(WarpWatch.Due(h, Now.AddHours(1), default, new()));
        Assert.False(WarpWatch.Due(h, Now, default, new(), Now.AddSeconds(-45)));
        Assert.False(WarpWatch.Due(h, Now, default, new(), intervalSeconds: 0));
        Assert.False(WarpWatch.Due(h with { RecentAt = [Now] }, Now, default, new()));
        Assert.False(WarpWatch.Due(h with { RecentAt = [Now, Now, Now] }, Now, default, new()));
        Assert.False(WarpWatch.Due(h with { Recent = [false, true, false] }, Now, default, new()));
        Assert.True(WarpWatch.Due(Misses(3, TimeSpan.FromMinutes(5)), Now, default, new(), intervalSeconds: 300));
    }

    [Fact]
    public void Three_misses_in_a_row_switch() =>
        Assert.True(WarpWatch.Due(Misses(3, TimeSpan.FromSeconds(30)), Now, DateTimeOffset.MinValue, new Queue<DateTimeOffset>()));

    [Fact]
    public void Two_misses_are_not_enough() =>
        Assert.False(WarpWatch.Due(Misses(2, TimeSpan.FromSeconds(30)), Now, DateTimeOffset.MinValue, new Queue<DateTimeOffset>()));

    [Fact]
    public void An_answer_never_switches() =>
        Assert.False(WarpWatch.Due(Misses(3, TimeSpan.FromSeconds(30)) with { Success = true, Failures = 0 }, Now, DateTimeOffset.MinValue, new Queue<DateTimeOffset>()));

    /// <summary>Девять промахов накопил прежний способ — новому нужны свои три.</summary>
    [Fact]
    public void Misses_of_the_previous_way_do_not_count()
    {
        var health = Misses(9, TimeSpan.FromMinutes(1));
        var lastSwitch = Now.AddMinutes(-4);

        // После смены прошло 4 минуты, промахов на новом способе — четыре (−3…0 мин): пора.
        Assert.True(WarpWatch.Due(health, Now, lastSwitch, new Queue<DateTimeOffset>([lastSwitch])));

        // Проверки раз в две минуты, смена 3,5 минуты назад: на новом способе только два промаха.
        Assert.False(WarpWatch.Due(Misses(9, TimeSpan.FromMinutes(2)), Now, Now.AddMinutes(-3.5), new Queue<DateTimeOffset>()));

        // Пауза после смены не вышла.
        Assert.False(WarpWatch.Due(health, Now, Now.AddSeconds(-90), new Queue<DateTimeOffset>()));
    }

    [Fact]
    public void A_full_round_in_half_an_hour_stops_switching()
    {
        var round = new Queue<DateTimeOffset>(Enumerable.Range(1, Warp.Ways.Count).Select(i => Now.AddMinutes(-4 * i - 4)));

        Assert.False(WarpWatch.Due(Misses(5, TimeSpan.FromSeconds(30)), Now, Now.AddMinutes(-8), round));
    }

    /// <summary>Долгий скан ещё идёт — смена до его конца ложная, пауза растёт (21.12).</summary>
    [Fact]
    public void Long_scan_gets_a_longer_pause()
    {
        var health = Misses(3, TimeSpan.FromSeconds(30));
        var lastSwitch = Now.AddMinutes(-4);

        // Turbo — пауза прежняя (3 минуты), четырёх минут хватает.
        Assert.True(WarpWatch.Due(health, Now, lastSwitch, new Queue<DateTimeOffset>([lastSwitch]),
            gap: WarpWatch.Pause(new AppSettings { AetherScanMode = "turbo" })));

        // Thorough скан длится минуты — пяти минут с прошлой смены нет, способу дают досканировать.
        Assert.False(WarpWatch.Due(health, Now, lastSwitch, new Queue<DateTimeOffset>([lastSwitch]),
            gap: WarpWatch.Pause(new AppSettings { AetherScanMode = "thorough" })));
    }

    [Fact]
    public void Unknown_scan_mode_keeps_the_plain_pause()
    {
        Assert.Equal(TimeSpan.FromMinutes(3), WarpWatch.Pause(new AppSettings()));
        Assert.Equal(TimeSpan.FromMinutes(3), WarpWatch.Pause(new AppSettings { AetherScanMode = "мусор" }));
    }

    [Fact]
    public void Ironclad_scan_gets_ten_minutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), WarpWatch.Pause(new AppSettings { AetherScanMode = "ironclad" }));
    }

    [Fact]
    public void Verified_scan_gets_seven_minutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(7), WarpWatch.Pause(new AppSettings { AetherScanMode = "verified" }));
    }

    // ── Память транспортов: порядок записи и кэш сторожа ──────────────────

    private static string TempFile() =>
        Path.Combine(Path.GetTempPath(), "warp-watch-" + Guid.NewGuid().ToString("N") + ".json");

    private static void Cleanup(string file)
    {
        WarpWatch.ResetRecorded();

        if (File.Exists(file))
            File.Delete(file);
    }

    [Fact]
    public void Failure_of_the_current_way_is_recorded_before_choosing_the_next()
    {
        var file = TempFile();

        try
        {
            WarpWatch.ResetRecorded();
            WarpWatch.RememberAll([3], success: true, at: Now - TimeSpan.FromMinutes(5), path: file);
            WarpWatch.RememberAll([0], success: false, at: Now, path: file);

            var stats = WarpWayMemory.Load(file);

            Assert.Contains(stats, stat => stat.Way == 0 && stat.Failures == 1);
            Assert.Equal(3, WarpWatch.PlanNext(0, null, stats, Now));
        }
        finally
        {
            Cleanup(file);
        }
    }

    [Fact]
    public void WireGuard_with_exit_policy_is_left_for_last()
    {
        // Только прямой WireGuard вместе с политикой стран выхода заведомо не поднимется (aether v2.5.0).
        Assert.Empty(WarpWatch.Unavailable(null));
        Assert.Empty(WarpWatch.Unavailable("  "));
        Assert.Equal([Warp.WireGuardWay], WarpWatch.Unavailable("!RU"));

        // Без памяти после 1 круг шёл бы на WireGuard (2); с политикой — сразу на gool H2 (3).
        Assert.Equal(Warp.WireGuardWay, WarpWatch.PlanNext(1, null, [], Now));
        Assert.Equal(3, WarpWatch.PlanNext(1, null, [], Now, "!RU"));

        // Без политики стран выхода — прежний порядок.
        Assert.Equal(Warp.WireGuardWay, WarpWatch.PlanNext(1, null, [], Now, null));
    }

    [Fact]
    public void Transport_menu_label_shows_what_is_known_about_the_way()
    {
        // Ничего не известно — только название; выбранный отмечен в конце.
        Assert.Equal("MASQUE, HTTP/2", WarpWatch.WayLabel(0, current: false, state: null, unavailable: false));
        Assert.Equal("MASQUE, HTTP/2  · выбран", WarpWatch.WayLabel(0, current: true, state: null, unavailable: false));

        // Память сторожа — теми же словами, что строка статистики под кнопкой.
        Assert.Equal("MASQUE, HTTP/2  · отвечает", WarpWatch.WayLabel(0, current: false, state: "отвечает", unavailable: false));
        Assert.Equal("Gool, MASQUE HTTP/2 + WireGuard  · молчит", WarpWatch.WayLabel(3, current: false, state: "молчит", unavailable: false));

        // Заведомо нерабочее сочетание — предупреждение вместо состояния, выбрать всё равно можно.
        Assert.Equal(
            "WireGuard  ⚠ с политикой стран выхода не поднимется  · выбран",
            WarpWatch.WayLabel(Warp.WireGuardWay, current: true, state: "отвечает", unavailable: true));
    }

    [Fact]
    public void Repeated_failure_in_a_later_round_is_recorded()
    {
        var file = TempFile();

        try
        {
            WarpWatch.ResetRecorded();
            WarpWatch.RememberAll([2], success: false, at: Now, path: file);
            WarpWatch.RememberAll([2], success: false, at: Now.AddMinutes(10), path: file);

            var stat = Assert.Single(WarpWayMemory.Load(file));

            Assert.Equal(2, stat.Failures);
            Assert.Equal(Now.AddMinutes(10), stat.LastFailAt);
        }
        finally
        {
            Cleanup(file);
        }
    }

    [Fact]
    public void Probe_and_current_failure_in_the_same_round_count_once()
    {
        var file = TempFile();

        try
        {
            WarpWatch.ResetRecorded();
            var udp = WarpWayMemory.UdpWays;

            WarpWatch.RememberAll(udp, success: false, at: Now, path: file);
            WarpWatch.RememberAll([udp[0]], success: false, at: Now, path: file);

            var stat = Assert.Single(WarpWayMemory.Load(file), item => item.Way == udp[0]);

            Assert.Equal(1, stat.Failures);
        }
        finally
        {
            Cleanup(file);
        }
    }

    [Fact]
    public void Success_after_probe_failure_is_recorded_immediately()
    {
        var file = TempFile();

        try
        {
            WarpWatch.ResetRecorded();
            WarpWatch.RememberAll([2], success: true, at: Now - TimeSpan.FromMinutes(5), path: file);
            WarpWatch.RememberAll([2], success: false, at: Now, path: file);
            WarpWatch.RememberAll([2], success: true, at: Now.AddSeconds(1), path: file);

            var stat = Assert.Single(WarpWayMemory.Load(file));

            Assert.Equal(2, stat.Successes);
            Assert.Equal(1, stat.Failures);
            Assert.Equal(Now.AddSeconds(1), stat.LastSuccessAt);
        }
        finally
        {
            Cleanup(file);
        }
    }

    [Fact]
    public void ResetRecorded_lets_success_be_written_again_after_forget()
    {
        var file = TempFile();

        try
        {
            WarpWatch.ResetRecorded();
            WarpWatch.RememberAll([2], success: true, at: Now, path: file);
            WarpWatch.RememberAll([2], success: true, at: Now.AddMinutes(1), path: file);

            Assert.Equal(1, Assert.Single(WarpWayMemory.Load(file)).Successes);

            WarpWatch.ResetRecorded();
            WarpWatch.RememberAll([2], success: true, at: Now.AddMinutes(2), path: file);

            Assert.Equal(2, Assert.Single(WarpWayMemory.Load(file)).Successes);
        }
        finally
        {
            Cleanup(file);
        }
    }
}
