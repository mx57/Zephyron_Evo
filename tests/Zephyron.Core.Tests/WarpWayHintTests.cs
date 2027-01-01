using Zephyron.Subscriptions;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Прямой WireGuard с политикой стран выхода не поднимается в Aether v2.5.0 —
/// карточка WARP предупреждает об этом сразу.
/// </summary>
public sealed class WarpWayHintTests
{
    [Theory]
    [InlineData(2, "!RU", true)]
    [InlineData(2, "  !RU  ", true)]
    [InlineData(2, "RU", true)]
    [InlineData(0, "!RU", false)]
    [InlineData(1, "!RU", false)]
    [InlineData(3, "!RU", false)]
    [InlineData(5, "!RU", false)]
    [InlineData(2, null, false)]
    [InlineData(2, "", false)]
    [InlineData(2, "   ", false)]
    [InlineData(99, "!RU", false)]
    public void WireGuardWithExitLoc_OnlyForDirectWireGuardWithPolicy(int way, string? exitLoc, bool expected)
    {
        Assert.Equal(expected, Warp.WireGuardWithExitLoc(way, exitLoc));
    }
}
