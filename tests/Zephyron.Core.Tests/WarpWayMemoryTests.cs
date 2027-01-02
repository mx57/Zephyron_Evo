using Zephyron.Subscriptions;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>Память транспортов сторожа WARP: порядок, cooldown и подозрение на порезку UDP.</summary>
public sealed class WarpWayMemoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.FromHours(3));

    private static string TempFile() => Path.Combine(Path.GetTempPath(), "warp-ways-" + Guid.NewGuid().ToString("N") + ".json");

    private static WarpWayStat Stat(int way, int successes, int failures, DateTimeOffset? successAt, DateTimeOffset? failAt) =>
        new(way, successes, failures, successAt, failAt);

    [Fact]
    public void Missing_file_is_empty_memory()
    {
        Assert.Empty(WarpWayMemory.Load(TempFile()));
    }

    [Fact]
    public void Garbage_file_is_empty_memory()
    {
        var file = TempFile();
        File.WriteAllText(file, "{ это не json");
        Assert.Empty(WarpWayMemory.Load(file));
    }

    [Fact]
    public void Record_saves_both_ways_and_reads_them_back()
    {
        var file = TempFile();

        WarpWayMemory.Record(2, success: false, file, Now - TimeSpan.FromMinutes(10));
        WarpWayMemory.Record(3, success: true, file, Now - TimeSpan.FromMinutes(5));

        var stats = WarpWayMemory.Load(file);

        Assert.Equal(2, stats.Count);
        Assert.Equal(2, stats[0].Way);
        Assert.Equal(1, stats[0].Failures);
        Assert.Equal(3, stats[1].Way);
        Assert.Equal(1, stats[1].Successes);
    }

    [Fact]
    public void Record_updates_the_same_way_in_place()
    {
        var file = TempFile();

        WarpWayMemory.Record(1, success: false, file, Now);
        WarpWayMemory.Record(1, success: true, file, Now.AddMinutes(1));

        var stat = Assert.Single(WarpWayMemory.Load(file));

        Assert.Equal(1, stat.Successes);
        Assert.Equal(1, stat.Failures);
        Assert.Equal(Now.AddMinutes(1), stat.LastSuccessAt);
        Assert.Equal(Now, stat.LastFailAt);
    }

    [Fact]
    public void Without_memory_the_candidate_is_the_plain_round_robin()
    {
        for (var way = 0; way < Warp.Ways.Count; way++)
            Assert.Equal(Warp.NextWay(way, null), WarpWayMemory.NextCandidate(way, null, [], Now));
    }

    [Fact]
    public void Incompatible_current_way_keeps_the_plain_next()
    {
        Assert.Equal(Warp.NextWay(Warp.WireGuardWay, Warp.CarrierTorReverse),
            WarpWayMemory.NextCandidate(Warp.WireGuardWay, Warp.CarrierTorReverse, [], Now));
    }

    [Fact]
    public void Recently_failed_way_moves_to_the_end()
    {
        var stats = new[] { Stat(2, 0, 1, null, Now - TimeSpan.FromMinutes(5)) };

        var order = WarpWayMemory.Order([0, 1, 2, 3], stats, Now);

        Assert.Equal(new[] { 0, 1, 3, 2 }, order);
    }

    [Fact]
    public void Recently_successful_way_moves_to_the_front()
    {
        var stats = new[] { Stat(3, 2, 0, Now - TimeSpan.FromMinutes(5), null) };

        var order = WarpWayMemory.Order([0, 1, 2, 3], stats, Now);

        Assert.Equal(new[] { 3, 0, 1, 2 }, order);
    }

    [Fact]
    public void All_bad_ways_stay_in_the_circle()
    {
        var when = Now - TimeSpan.FromMinutes(1);
        var stats = Enumerable.Range(0, 4).Select(way => Stat(way, 0, 1, null, when)).ToArray();

        Assert.Equal(new[] { 0, 1, 2, 3 }, WarpWayMemory.Order([0, 1, 2, 3], stats, Now));
    }

    [Fact]
    public void Candidate_jumps_over_the_recently_failed_way()
    {
        // Способ 1 упал минуту назад: обычный круг после 0 взял бы его, память меняет на 2.
        var stats = new[] { Stat(1, 0, 1, null, Now - TimeSpan.FromMinutes(1)) };

        Assert.Equal(1, Warp.NextWay(0, null));
        Assert.Equal(2, WarpWayMemory.NextCandidate(0, null, stats, Now));
    }

    [Fact]
    public void Success_after_a_failure_cancels_the_badness()
    {
        var stat = Stat(0, 1, 3, Now - TimeSpan.FromMinutes(1), Now - TimeSpan.FromMinutes(30));

        Assert.True(WarpWayMemory.IsGood(stat, Now));
        Assert.False(WarpWayMemory.IsBad(stat, Now));
    }

    [Fact]
    public void Stale_outcomes_are_neither_good_nor_bad()
    {
        var stale = Now - WarpWayMemory.Cooldown - TimeSpan.FromMinutes(1);
        var stat = Stat(2, 4, 0, stale, null);

        Assert.False(WarpWayMemory.IsGood(stat, Now));
        Assert.False(WarpWayMemory.IsBad(stat, Now));
    }

    [Fact]
    public void Udp_block_needs_both_udp_ways_dead_and_a_live_tcp_way()
    {
        var dead = Now - TimeSpan.FromMinutes(3);
        var alive = Now - TimeSpan.FromMinutes(2);

        var oneUdp = new[] { Stat(Warp.WireGuardWay, 0, 1, null, dead) };
        Assert.False(WarpWayMemory.LooksUdpBlocked(oneUdp, Now));

        var bothUdp = new[]
        {
            Stat(Warp.WireGuardWay, 0, 1, null, dead),
            Stat(WarpWayMemory.GoolClassicWay, 0, 1, null, dead),
        };
        Assert.False(WarpWayMemory.LooksUdpBlocked(bothUdp, Now));

        var withTcp = bothUdp.Append(Stat(3, 1, 0, alive, null)).ToList();
        Assert.True(WarpWayMemory.LooksUdpBlocked(withTcp, Now));
    }

    // ── Пробник UDP: отнесение способов к транспорту и вердикт (22.12) ────

    [Fact]
    public void Udp_and_tcp_ways_split_the_whole_circle()
    {
        // Ни один способ не попадает в оба списка.
        Assert.Empty(WarpWayMemory.UdpWays.Intersect(WarpWayMemory.TcpWays));

        // Вместе — весь круг, без дыр и повторов.
        Assert.Equal(
            Enumerable.Range(0, Warp.Ways.Count),
            WarpWayMemory.UdpWays.Concat(WarpWayMemory.TcpWays).OrderBy(way => way));

        // Прямой WireGuard и классический WARP-in-WARP живут в UDP-списке.
        Assert.Contains(Warp.WireGuardWay, WarpWayMemory.UdpWays);
        Assert.Contains(WarpWayMemory.GoolClassicWay, WarpWayMemory.UdpWays);
    }

    [Fact]
    public void Udp_ways_are_quic_and_wireguard_by_profile()
    {
        Assert.Equal(
            new[]
            {
                Warp.AetherProfile.MasqueH3, Warp.AetherProfile.WireGuard, Warp.AetherProfile.GoolH3,
                Warp.AetherProfile.GoolClassic, Warp.AetherProfile.MimH3,
            }.OrderBy(profile => profile),
            WarpWayMemory.UdpWays.Select(way => Warp.Ways[way]).OrderBy(profile => profile));

        Assert.Equal(
            new[] { Warp.AetherProfile.MasqueH2, Warp.AetherProfile.GoolH2, Warp.AetherProfile.MimH2 }
                .OrderBy(profile => profile),
            WarpWayMemory.TcpWays.Select(way => Warp.Ways[way]).OrderBy(profile => profile));
    }

    [Fact]
    public void Dead_udp_with_live_tcp_delays_the_udp_ways() =>
        Assert.Equal(WarpWayMemory.UdpWays, WarpWayMemory.WaysDelayedByProbe(udpAlive: false, tcpAlive: true));

    [Fact]
    public void Live_udp_with_dead_tcp_delays_the_tcp_ways() =>
        Assert.Equal(WarpWayMemory.TcpWays, WarpWayMemory.WaysDelayedByProbe(udpAlive: true, tcpAlive: false));

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(false, false)]
    public void Any_other_verdict_delays_nothing(bool udpAlive, bool? tcpAlive) =>
        Assert.Empty(WarpWayMemory.WaysDelayedByProbe(udpAlive, tcpAlive));

    [Fact]
    public void Probe_verdict_walks_the_candidate_onto_the_live_transport()
    {
        var file = TempFile();

        // Сторож сменил способ — пробник сказал «UDP режется»: QUIC- и WireGuard-способы
        // разом уходят в конец, и перебор продолжается по TCP.
        foreach (int way in WarpWayMemory.WaysDelayedByProbe(udpAlive: false, tcpAlive: true))
            WarpWayMemory.Record(way, success: false, file, Now - TimeSpan.FromMinutes(1));

        var stats = WarpWayMemory.Load(file);

        // С мёртвого WireGuard — сразу TCP, а не такой же мёртвый QUIC следом в круге.
        var fromWireGuard = WarpWayMemory.NextCandidate(Warp.WireGuardWay, null, stats, Now);
        Assert.Contains(fromWireGuard, WarpWayMemory.TcpWays);

        // И дальше по кругу — тоже TCP, пока живые есть.
        Assert.Contains(WarpWayMemory.NextCandidate(fromWireGuard, null, stats, Now), WarpWayMemory.TcpWays);
    }

    [Fact]
    public void When_every_way_is_bad_the_plain_circle_stays()
    {
        var when = Now - TimeSpan.FromMinutes(1);
        var stats = Enumerable.Range(0, Warp.Ways.Count).Select(way => Stat(way, 0, 1, null, when)).ToArray();

        Assert.Equal(Warp.NextWay(0, null), WarpWayMemory.NextCandidate(0, null, stats, Now));
    }

    // ── Статистика транспортов строкой (карточка WARP) ────────────────────

    [Fact]
    public void Describe_shows_alive_and_dead_ways()
    {
        var stats = new[]
        {
            Stat(0, 3, 0, Now - TimeSpan.FromMinutes(12), null),
            Stat(2, 0, 5, null, Now - TimeSpan.FromMinutes(26)),
        };

        var text = WarpWayMemory.Describe(stats, Now);

        Assert.Contains("MASQUE H2: отвечает — успех 12 мин назад (3 успеха)", text);
        Assert.Contains("WireGuard: молчит — провал 26 мин назад (5 провалов)", text);
    }

    [Fact]
    public void Describe_marks_stale_history_by_counts()
    {
        // Исходы старее двух часов: ни «отвечает», ни «молчит» — только счётчики.
        // Провал на 2 ч 5 мин — уже за кулдауном, ровно два часа ещё «молчит».
        var stats = new[] { Stat(4, 2, 4, Now - TimeSpan.FromHours(3), Now - TimeSpan.FromMinutes(125)) };

        var text = WarpWayMemory.Describe(stats, Now);

        Assert.Contains("gool H3: 2 успеха, 4 провала — исход 2 ч назад", text);
        Assert.DoesNotContain("отвечает", text);
        Assert.DoesNotContain("молчит", text);
    }

    [Fact]
    public void Describe_without_history_is_empty()
    {
        Assert.Empty(WarpWayMemory.Describe([], Now));
    }

    [Fact]
    public void Describe_skips_records_with_nothing_to_say()
    {
        var stats = new[] { Stat(3, 0, 0, null, null) };

        Assert.Empty(WarpWayMemory.Describe(stats, Now));
    }

    [Fact]
    public void Describe_joins_ways_in_ladder_order()
    {
        var when = Now - TimeSpan.FromMinutes(5);
        var stats = new[]
        {
            Stat(2, 0, 1, null, when),
            Stat(0, 1, 0, when, null),
        };

        var text = WarpWayMemory.Describe(stats, Now);

        Assert.StartsWith("MASQUE H2", text);
        Assert.True(text.IndexOf("MASQUE H2", StringComparison.Ordinal) < text.IndexOf("WireGuard", StringComparison.Ordinal));
    }

    [Fact]
    public void Describe_agrees_numbers_with_russian_grammar()
    {
        var stats = new[]
        {
            Stat(0, 1, 0, Now - TimeSpan.FromMinutes(1), null),   // отвечает: 1 успех
            Stat(2, 1, 11, Now - TimeSpan.FromHours(3), Now - TimeSpan.FromMinutes(1)),  // молчит: 11 провалов
            Stat(3, 21, 0, Now - TimeSpan.FromMinutes(2), null),  // отвечает: 21 успех
        };

        var text = WarpWayMemory.Describe(stats, Now);

        Assert.Contains("(1 успех)", text);
        Assert.Contains("(11 провалов)", text);
        Assert.Contains("(21 успех)", text);
    }

    [Fact]
    public void Describe_says_just_now_for_a_fresh_outcome()
    {
        var stats = new[] { Stat(0, 1, 0, Now - TimeSpan.FromSeconds(20), null) };

        Assert.Contains("успех только что", WarpWayMemory.Describe(stats, Now));
    }

    // ── Забыть память (кнопка карточки) ───────────────────────────────────

    [Fact]
    public void Forget_wipes_the_memory_clean()
    {
        var file = TempFile();
        WarpWayMemory.Record(0, success: true, file, Now);
        WarpWayMemory.Record(2, success: false, file, Now);

        Assert.True(WarpWayMemory.Forget(file));
        Assert.Empty(WarpWayMemory.Load(file));

        // Повторно — стирать уже нечего.
        Assert.False(WarpWayMemory.Forget(file));
    }

    [Fact]
    public void Forget_without_a_file_is_false()
    {
        Assert.False(WarpWayMemory.Forget(TempFile()));
    }

    // ── Исход разом нескольким способам (вердикт пробника) ───────────────

    [Fact]
    public void RecordMany_writes_all_ways_at_once_and_keeps_their_stats()
    {
        var file = TempFile();
        WarpWayMemory.Record(3, success: true, file, Now - TimeSpan.FromHours(1));

        WarpWayMemory.RecordMany(WarpWayMemory.UdpWays, success: false, file, Now);

        var stats = WarpWayMemory.Load(file);

        Assert.Contains(stats, stat => stat.Way == 3 && stat.Successes == 1 && stat.LastSuccessAt == Now - TimeSpan.FromHours(1));

        foreach (int way in WarpWayMemory.UdpWays)
        {
            var stat = Assert.Single(stats, item => item.Way == way);
            Assert.Equal(1, stat.Failures);
            Assert.Equal(Now, stat.LastFailAt);
        }
    }

    [Fact]
    public void RecordMany_skips_duplicates_and_out_of_range_ways()
    {
        var file = TempFile();

        WarpWayMemory.RecordMany([0, 0, -1, Warp.Ways.Count, 1], success: false, file, Now);

        var stats = WarpWayMemory.Load(file);

        Assert.Equal(2, stats.Count);
        Assert.Equal(1, Assert.Single(stats, stat => stat.Way == 0).Failures);
        Assert.Equal(1, Assert.Single(stats, stat => stat.Way == 1).Failures);
    }

    [Fact]
    public void RecordMany_with_no_valid_ways_leaves_memory_alone()
    {
        var file = TempFile();

        WarpWayMemory.RecordMany([-1, Warp.Ways.Count], success: false, file, Now);

        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Failed_current_way_jumps_to_the_recently_successful_one()
    {
        var failedCurrent = Stat(0, 0, 1, null, Now - TimeSpan.FromSeconds(1));
        var liveOther = Stat(3, 1, 0, Now - TimeSpan.FromMinutes(5), null);

        Assert.Equal(3, WarpWayMemory.NextCandidate(0, null, [failedCurrent, liveOther], Now));

        // Без свежего провала текущего 0 нейтрален — выбор берёт соседа 1, а не живой 3.
        Assert.Equal(1, WarpWayMemory.NextCandidate(0, null, [liveOther], Now));
    }

    [Fact]
    public void Unavailable_way_goes_after_everything_else()
    {
        // Прямой WireGuard (2) с политикой стран выхода не поднимается: после 1 круг идёт на 3, а не на 2.
        var wg = new[] { Warp.WireGuardWay };

        Assert.Equal(Warp.WireGuardWay, Warp.NextWay(1, null));
        Assert.Equal(3, WarpWayMemory.NextCandidate(1, null, [], Now, wg));
        Assert.Equal(new[] { 0, 1, 3, 4, 5, 6, 7, 2 }, WarpWayMemory.Order([0, 1, 2, 3, 4, 5, 6, 7], [], Now, wg));
    }

    [Fact]
    public void Unavailable_way_still_gets_its_turn_when_all_else_failed()
    {
        var when = Now - TimeSpan.FromMinutes(1);
        var stats = Enumerable.Range(0, Warp.Ways.Count)
            .Where(way => way != Warp.WireGuardWay)
            .Select(way => Stat(way, 0, 1, null, when))
            .ToList();
        var wg = new[] { Warp.WireGuardWay };

        var order = WarpWayMemory.Order(Warp.WaysFor(null), stats, Now, wg);

        // Не запрет: когда всё остальное недавно падало, очередь всё равно доходит до WireGuard.
        Assert.Equal(Warp.WireGuardWay, order[^1]);
        Assert.Equal(Warp.Ways.Count, order.Count);
    }

    [Fact]
    public void Unavailable_way_is_left_for_last_in_the_circle()
    {
        var when = Now - TimeSpan.FromMinutes(1);

        // Всё, кроме WireGuard, недавно падало; способ 1 пал последним — он в конце очереди падавших.
        var stats = Enumerable.Range(0, Warp.Ways.Count)
            .Where(way => way != Warp.WireGuardWay)
            .Select(way => Stat(way, 0, 1, null, way == 1 ? when : when - TimeSpan.FromMinutes(5)))
            .ToList();
        var wg = new[] { Warp.WireGuardWay };

        // Круг прошёл всех падавших — следующий и есть отложенный WireGuard: не запрет, а очередь.
        Assert.Equal(Warp.WireGuardWay, WarpWayMemory.NextCandidate(1, null, stats, Now, wg));

        // А пока есть нейтральный способ (4), до WireGuard очередь не доходит.
        var withNeutral = stats.Where(stat => stat.Way != 4).ToList();

        Assert.Equal(4, WarpWayMemory.NextCandidate(1, null, withNeutral, Now, wg));
    }

    [Fact]
    public void No_unavailable_list_keeps_the_old_order()
    {
        var stats = new[] { Stat(2, 0, 1, null, Now - TimeSpan.FromMinutes(5)) };

        Assert.Equal(WarpWayMemory.Order([0, 1, 2, 3], stats, Now), WarpWayMemory.Order([0, 1, 2, 3], stats, Now, null));
        Assert.Equal(WarpWayMemory.NextCandidate(0, null, stats, Now), WarpWayMemory.NextCandidate(0, null, stats, Now, []));
    }

    [Fact]
    public void State_names_the_way_by_the_same_rules_as_the_order()
    {
        var stats = new[]
        {
            Stat(1, 2, 0, Now - TimeSpan.FromMinutes(5), null),
            Stat(2, 0, 1, null, Now - TimeSpan.FromMinutes(5)),
            Stat(3, 1, 1, Now - TimeSpan.FromHours(3), Now - TimeSpan.FromHours(4)),
        };

        Assert.Equal("отвечает", WarpWayMemory.State(stats, 1, Now));
        Assert.Equal("молчит", WarpWayMemory.State(stats, 2, Now));

        // Старая история — ни то ни другое; без истории — тоже.
        Assert.Null(WarpWayMemory.State(stats, 3, Now));
        Assert.Null(WarpWayMemory.State(stats, 4, Now));
        Assert.Null(WarpWayMemory.State([], 1, Now));
    }
}
