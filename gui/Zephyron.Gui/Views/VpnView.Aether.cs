using System.Windows;
using Zephyron.Core;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;

namespace Zephyron.Gui.Views;

/// <summary>
/// Пресеты и обслуживание карточки WARP — отдельным файлом частичного класса,
/// по образцу RoutesView.Drag: сама карточка уже большая, а живучесть
/// (пресеты, память транспортов) приходит и уходит своими правками.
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

    /// <summary>
    /// Стереть память транспортов (<see cref="WarpWayMemory.Forget"/>): история
    /// успехов и провалов живёт два часа, и при смене сети старые вердикты
    /// водят перебор стороной. Строка статистики под «Транспортом» уходит
    /// вместе с файлом — ShowWarp перерисует карточку.
    /// </summary>
    private void OnWarpWaysForget(object sender, RoutedEventArgs e)
    {
        try
        {
            var forgotten = WarpWayMemory.Forget();

            // Кэш сторожа тоже забыт: иначе после стирания первые исходы не
            // записались бы, а пробник полчаса не трогал бы сеть.
            WarpWatch.ResetRecorded();

            AetherDiagStatus.Text = forgotten
                ? "Память транспортов стёрта: перебор способов пойдёт с чистого листа."
                : "Памяти транспортов ещё нет — стирать нечего.";
        }
        catch (Exception ex)
        {
            AetherDiagStatus.Text = "Память транспортов не стёрлась: " + ex.GetBaseException().Message;
        }

        ShowWarp(AppSettings.Load(AppSettings.DefaultPath));
    }
}
