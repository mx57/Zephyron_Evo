using Zephyron.Supervisor;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Aether называет причину отказа строкой «Error: …» — с заглавной буквы, когда дело
/// в регистрации записи WARP. Программа искала строку только с маленькой, теряла её
/// и писала «процесс завершился с кодом 1» без слов движка и без совета.
/// </summary>
public sealed class AetherExitAdviceTests
{
    [Theory]
    [InlineData("error: invalid value 'x' for '--scan <mode>'")]
    [InlineData("Error: api: registration: io: Connection refused (os error 111)")]
    [InlineData("ERROR: something else")]
    public void AetherFailureLineIsFoundInAnyCase(string line)
    {
        Assert.True(AetherService.IsEngineFailure(line));
    }

    [Theory]
    [InlineData("[2027-01-02T12:10:49.056Z WARN  aether::account] [!] registration retry 4/4 by api.devices.cloudflare.com in 4.1s: api: registration: io: Connection refused (os error 111)", false)]
    [InlineData("[2027-01-02T12:08:22.277Z INFO  aether] Aether v2.5.0", false)]
    public void EngineChatterIsNotAFailureLine(string line, bool expected)
    {
        Assert.Equal(expected, AetherService.IsEngineFailure(line));
    }

    [Theory]
    [InlineData("Error: api: registration: io: Connection refused (os error 111)", true)]
    [InlineData("Error: api: registration: connection timed out", true)]
    [InlineData("Error: registration returned empty token (cloudflare refused this network; the address looks flagged, try again later)", true)]
    [InlineData("Error: could not register the wireguard identity", true)]
    [InlineData("Error: invalid value 'x' for '--scan <mode>'", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void RegistrationFailureIsRecognizedByTheEngineWords(string? line, bool expected) =>
        Assert.Equal(expected, AetherService.RegistrationFailed(line));
}
