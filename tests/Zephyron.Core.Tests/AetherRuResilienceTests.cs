using Zephyron.Core;
using Zephyron.Proxy;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Живучесть WARP в сетях, режущих отдельные транспорты: маркеры неудачи скана движка,
/// честный вердикт «warp=off» у проверки выхода и пресет «Сети РФ».
/// </summary>
public sealed class AetherRuResilienceTests
{
    [Theory]
    [InlineData("scan deadline reached with no endpoint")]
    [InlineData("INFO scan deadline reached")]
    [InlineData("WARN candidate failed: no endpoint left")]
    [InlineData("2026-12-21T12:00:00Z error verify timeout for 162.159.198.2:2408")]
    public void Engine_scan_failures_are_recognized(string line) =>
        Assert.True(AetherService.ScanFailed(line));

    [Theory]
    [InlineData("tunnel established")]
    [InlineData("handshake_confirmed")]
    [InlineData("socks5 server listening on 127.0.0.1:21841")]
    [InlineData("using cloudflare edge 162.159.192.1")]
    [InlineData("candidate ok 162.159.198.2:8443")]
    [InlineData("cached edge no longer answers, rescanning")]
    [InlineData("exit location HK rejected (exit must be in DE)")]
    [InlineData("the exit location could not be read")]
    [InlineData("")]
    public void Ordinary_lines_are_not_scan_failures(string line) =>
        Assert.False(AetherService.ScanFailed(line));

    // ── Политика стран выхода: движок не открывает SOCKS, а журнал объясняет почему ──

    [Theory]
    // Живой вывод aether v2.5.0, прямой WireGuard с --exit-loc (31.12): страна не читается.
    [InlineData("[-] WireGuard tunnel ended: the exit location could not be read, so the policy cannot be honoured; reconnecting")]
    [InlineData("could not read the exit of wireguard: looking up the exit location timed out")]
    // MASQUE с --exit-loc DE из HK-выхода: страна прочитана и отвергнута.
    [InlineData("[-] exit location HK rejected (exit must be in DE)")]
    [InlineData("[-] MASQUE tunnel ended: exit location HK does not satisfy the requested policy; reconnecting")]
    public void Exit_loc_failures_are_recognized(string line) =>
        Assert.NotNull(AetherService.ExitLocFailed(line));

    [Fact]
    public void Unreadable_exit_location_explains_the_wireguard_case()
    {
        var note = AetherService.ExitLocFailed("[-] WireGuard tunnel ended: the exit location could not be read, so the policy cannot be honored; reconnecting");

        Assert.NotNull(note);
        Assert.Contains("не смог прочитать страну выхода", note);
        Assert.Contains("SOCKS не открывается", note);
        Assert.Contains("WireGuard", note);
    }

    [Fact]
    public void Rejected_exit_location_names_the_country()
    {
        var note = AetherService.ExitLocFailed("[-] exit location HK rejected (exit must be in DE)");

        Assert.NotNull(note);
        Assert.Contains("страна выхода HK не входит в политику --exit-loc", note);
    }

    [Fact]
    public void Rejected_exit_location_without_a_country_is_still_explained()
    {
        var note = AetherService.ExitLocFailed("[-] MASQUE tunnel ended: exit location does not satisfy the requested policy; reconnecting");

        Assert.NotNull(note);
        Assert.Contains("страна выхода не входит в политику --exit-loc", note);
        Assert.DoesNotContain("  ", note);
    }

    [Theory]
    [InlineData("INFO  aether::exitloc] [+] masque exit: 104.28.215.69, HK via HKG, 24ms to cloudflare, warp on")]
    [InlineData("[+] exit location HK accepted")]
    [InlineData("tunnel validated")]
    [InlineData("scan deadline reached with no endpoint")]
    [InlineData("")]
    public void Ordinary_lines_are_not_exit_loc_failures(string line) =>
        Assert.Null(AetherService.ExitLocFailed(line));

    // ── Вердикт «warp=off»: выход есть, но мимо WARP ──────────────────────

    private static AetherEgressResult Result(bool warp, bool? allowed = null) =>
        new(new AetherTrace("203.0.113.10", warp ? "DE" : "RU", "FRA", warp, "ip=203.0.113.10\nloc=" + (warp ? "de" : "ru")), null, allowed);

    [Fact]
    public void Warp_off_line_is_flagged_as_a_leak()
    {
        var text = AetherEgress.Describe(Result(warp: false), expectWarp: true);

        Assert.Contains("warp=off", text);
        Assert.Contains("мимо WARP", text);
    }

    [Fact]
    public void Warp_on_line_has_no_leak_warning()
    {
        var text = AetherEgress.Describe(Result(warp: true), expectWarp: true);

        Assert.Contains("warp=on", text);
        Assert.DoesNotContain("мимо WARP", text);
    }

    [Fact]
    public void Carrier_line_never_expects_warp()
    {
        // Строка носителя (Tor/Psiphon) без expectWarp: warp=off там — норма.
        Assert.DoesNotContain("мимо WARP", AetherEgress.Describe(Result(warp: false)));
    }

    [Fact]
    public void Pair_marks_only_the_warp_line()
    {
        var pair = new AetherEgressPair(Result(warp: false), Result(warp: false), null, "Тор");
        var lines = AetherEgress.Describe(pair);

        var warpLine = Assert.Single(lines, line => line.StartsWith("WARP:", StringComparison.Ordinal));
        Assert.Contains("мимо WARP", warpLine);

        var carrierLine = Assert.Single(lines, line => line.StartsWith("Носитель", StringComparison.Ordinal));
        Assert.DoesNotContain("мимо WARP", carrierLine);
    }

    [Fact]
    public void Pair_fails_on_warp_leak_and_policy_violation()
    {
        var ok = Result(warp: true, allowed: true);
        var denied = Result(warp: true, allowed: false);
        var leaked = Result(warp: false, allowed: true);

        Assert.True(new AetherEgressPair(ok, null, null, "обычный WARP").Ok);
        Assert.False(new AetherEgressPair(denied, null, null, "обычный WARP").Ok);
        Assert.False(new AetherEgressPair(leaked, null, null, "обычный WARP").Ok);
        Assert.False(new AetherEgressPair(ok, denied, null, "Тор").Ok);
    }

    [Fact]
    public void Carrier_warp_off_is_normal_but_policy_is_checked()
    {
        var warp = Result(warp: true, allowed: true);
        var carrier = Result(warp: false, allowed: true);

        Assert.True(new AetherEgressPair(warp, carrier, "DE", "Psiphon").Ok);
        Assert.False(new AetherEgressPair(warp, carrier with { Allowed = false }, "DE", "Psiphon").Ok);
    }

    // ── Пресет «Сети РФ»: одним нажатием — настройки под DPI/ТСПУ ─────────

    private static AetherWiring Wiring() => new(21841, null, ExitThroughDetour: false);

    [Fact]
    public void Ru_preset_sets_fragment_noize_and_exit_loc()
    {
        var before = new AppSettings();
        var after = AetherRuPreset.Apply(before);

        Assert.True(after.AetherFragment);
        Assert.True(after.AetherFragmentWireguard);
        Assert.Equal("firewall", after.AetherNoize);
        Assert.Equal("!RU", after.AetherExitLoc);
    }

    [Fact]
    public void Ru_preset_touches_nothing_else()
    {
        // Скан, кэш краёв, MTU и фрагменты остаются как были: пресет прикрывает
        // подпись TLS (включая WireGuard) и страну края, а не переворачивает настройки.
        var before = new AppSettings
        {
            AetherScanMode = "verified",
            AetherCacheEdges = false,
            AetherMtu = 1320,
            AetherFragmentWireguard = false,
        };
        var after = AetherRuPreset.Apply(before);

        Assert.Equal("verified", after.AetherScanMode);
        Assert.False(after.AetherCacheEdges);
        Assert.Equal(1320, after.AetherMtu);
        Assert.True(after.AetherFragmentWireguard);
    }

    [Fact]
    public void Ru_preset_values_reach_the_engine()
    {
        var settings = AetherRuPreset.Apply(new AppSettings());

        // Политика стран выхода проходит нормализацию как есть.
        Assert.Equal("!RU", AetherService.NormalizeExitLoc(settings.AetherExitLoc));

        var args = AetherService.Arguments(Warp.AetherProfile.MasqueH2, settings, Wiring(), ipv6: false);

        Assert.Contains("--fragment", args);
        Assert.Equal("firewall", Pair(args, "--noize"));
        Assert.Equal("!RU", Pair(args, "--exit-loc"));

        // Резервные UDP-профили тоже режут TLS-приветствие по пресету.
        var wg = AetherService.Arguments(Warp.AetherProfile.WireGuard, settings, Wiring(), ipv6: false);
        Assert.Contains("--fragment", wg);

        var h3 = AetherService.Arguments(Warp.AetherProfile.MasqueH3, settings, Wiring(), ipv6: false);
        Assert.Contains("--fragment", h3);
    }

    private static string Pair(IReadOnlyList<string> args, string flag)
    {
        var index = args.ToList().IndexOf(flag);

        Assert.True(index >= 0 && index + 1 < args.Count, $"нет флага {flag}");
        return args[index + 1];
    }
}

