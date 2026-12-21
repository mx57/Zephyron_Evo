using Zephyron.Supervisor;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Живучесть WARP в сетях, режущих отдельные транспорты: маркеры неудачи скана движка
/// и честный вердикт «warp=off» у проверки выхода.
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
    [InlineData("")]
    public void Ordinary_lines_are_not_scan_failures(string line) =>
        Assert.False(AetherService.ScanFailed(line));
}
