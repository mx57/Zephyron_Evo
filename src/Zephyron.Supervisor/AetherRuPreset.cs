using Zephyron.Core;

namespace Zephyron.Supervisor;

/// <summary>
/// Пресет «Сети РФ» для карточки WARP: одним нажатием настройки движка под
/// DPI/ТСПУ — разрез TLS-приветствия, шум firewall и страны выхода без РФ.
/// </summary>
/// <remarks>
/// <para>
/// Транспорт пресет намеренно не выбирает: в сетях с порезкой UDP живы
/// HTTP/2-транспорта, и перебор сходится на них сам — по памяти исходов
/// (<see cref="Zephyron.Subscriptions.WarpWayMemory"/>) и пробнику прямого UDP
/// (<see cref="AetherUdpProbe"/>). Пресет прикрывает подпись TLS-приветствия
/// и просит край не из РФ.
/// </para>
/// <para>
/// Значения живут здесь, а не в обработчике карточки: их видно в тестах
/// Core, и пресет может позвать кто угодно — окно, CLI, будущие рецепты.
/// Остальные настройки не трогает: скан, кэш краёв и транспорт остаются
/// как были.
/// </para>
/// </remarks>
public static class AetherRuPreset
{
    /// <summary>Шумовой профиль: firewall — обманный трафик, устойчивый к DPI-профилированию.</summary>
    public const string Noize = "firewall";

    /// <summary>Политика стран выхода: все страны, кроме РФ (в РФ-краю WARP теряет смысл зарубежного выхода).</summary>
    public const string ExitLoc = "!RU";

    /// <summary>
    /// Применить пресет к настройкам: разрез приветствия включён (включая
    /// резервные WireGuard/gool-classic), шум firewall, страны выхода без РФ.
    /// </summary>
    public static AppSettings Apply(AppSettings settings) =>
        settings with
        {
            AetherFragment = true,
            AetherFragmentWireguard = true,
            AetherNoize = Noize,
            AetherExitLoc = ExitLoc,
        };

    /// <summary>Строка для статуса карточки после применения.</summary>
    public static string Summary =>
        "Пресет «Сети РФ»: разрез TLS-приветствия (включая WireGuard), шум firewall, страны выхода без RU (!RU).";
}
