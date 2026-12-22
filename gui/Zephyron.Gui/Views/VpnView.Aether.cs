using System.Windows;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Views;

/// <summary>
/// Пресеты карточки WARP — отдельным файлом частичного класса, по образцу
/// RoutesView.Drag: сама карточка уже большая, а пресеты приходят и уходят.
/// </summary>
public partial class VpnView
{
    /// <summary>
    /// Пресет «Сети РФ» (банк идей 21.12, TODO «на потом»): одним кликом —
    /// разрез TLS-приветствия, шум firewall и страны выхода без RU. Значения —
    /// в <see cref="AetherRuPreset"/> (тесты Core); транспорт не трогаем: его
    /// подбирает сторож по памяти и пробнику UDP.
    /// </summary>
    private void OnAetherRuPreset(object sender, RoutedEventArgs e) =>
        SaveAether(AetherRuPreset.Apply, AetherRuPreset.Summary);
}
