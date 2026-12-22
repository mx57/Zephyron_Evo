using System.IO;
using System.Linq;
using Xunit;

namespace Zephyron.Gui.Tests;

/// <summary>
/// Текст путей в разметке окна: XAML не ест экранирование C#, поэтому двойной
/// обратный слэш в подсказке виден человеку как есть — двумя слэшами.
/// </summary>
public sealed class PathTextTests
{
    private static string Folder => Path.Combine(AppContext.BaseDirectory, "Xaml");

    [Fact]
    public void Xaml_paths_do_not_show_double_backslashes()
    {
        var offenders = Directory.GetFiles(Folder, "*.xaml")
            .SelectMany(file => File.ReadAllLines(file)
                .Select((line, index) => (File: Path.GetFileName(file), Line: index + 1, Text: line)))
            .Where(item => item.Text.Contains("\\\\", StringComparison.Ordinal))
            .Select(item => $"{item.File}:{item.Line}: {item.Text.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0, "Двойной обратный слэш в XAML:\n" + string.Join("\n", offenders));
    }
}
