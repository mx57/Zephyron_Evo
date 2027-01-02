using Zephyron.Supervisor.Evolution;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Часы эволюции: прошло, средний замер и верхняя оценка остатка — по отметкам
/// времени между настоящими замерами особей.
/// </summary>
public sealed class EvolutionClockTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void First_measurement_sets_no_average()
    {
        var clock = new EvolutionClock(Start);

        clock.MeasurementDone(Start + TimeSpan.FromSeconds(20));

        Assert.Equal(1, clock.Measured);
        Assert.Equal(TimeSpan.Zero, clock.AverageMeasurement);
        Assert.Equal(TimeSpan.Zero, clock.Remaining(Progress(generation: 1, max: 3, size: 8, evaluated: 1)));
    }

    [Fact]
    public void Average_is_the_gap_between_real_measurements()
    {
        var clock = new EvolutionClock(Start);

        clock.MeasurementDone(Start + TimeSpan.FromSeconds(20));
        clock.MeasurementDone(Start + TimeSpan.FromSeconds(32));
        clock.MeasurementDone(Start + TimeSpan.FromSeconds(45));
        clock.MeasurementDone(Start + TimeSpan.FromSeconds(53));

        Assert.Equal(4, clock.Measured);
        Assert.Equal(TimeSpan.FromSeconds(11), clock.AverageMeasurement);
        Assert.Equal(TimeSpan.FromSeconds(53), clock.Elapsed(Start + TimeSpan.FromSeconds(53)));
    }

    [Fact]
    public void Remaining_covers_the_rest_of_generations_and_finalists()
    {
        var clock = new EvolutionClock(Start);
        clock.MeasurementDone(Start);
        clock.MeasurementDone(Start + TimeSpan.FromSeconds(10));

        // Поколение 1 из 3, 3 из 8 оценено: 5 в поколении + 16 в двух следующих + 9 финалистов = 30 замеров по 10 с.
        var remaining = clock.Remaining(Progress(generation: 1, max: 3, size: 8, evaluated: 3));

        Assert.Equal(TimeSpan.FromMinutes(5), remaining);
    }

    [Fact]
    public void Last_generation_counts_only_its_own_rest()
    {
        var clock = new EvolutionClock(Start);
        clock.MeasurementDone(Start);
        clock.MeasurementDone(Start + TimeSpan.FromSeconds(10));

        var remaining = clock.Remaining(Progress(generation: 3, max: 3, size: 8, evaluated: 8));

        Assert.Equal(TimeSpan.FromSeconds(90), remaining);
    }

    [Fact]
    public void Reports_from_finalists_give_no_estimate()
    {
        var clock = new EvolutionClock(Start);
        clock.MeasurementDone(Start);
        clock.MeasurementDone(Start + TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.Zero, clock.Remaining(Progress(generation: 3, max: 3, size: 0, evaluated: 0)));
        Assert.Equal(TimeSpan.Zero, clock.Remaining(Progress(generation: 3, max: 0, size: 8, evaluated: 3)));
    }

    [Theory]
    [InlineData(0, false, "0 с")]
    [InlineData(45, false, "45 с")]
    [InlineData(45, true, "1 мин")]
    [InlineData(60, false, "1 мин")]
    [InlineData(200, false, "3 мин 20 с")]
    [InlineData(200, true, "4 мин")]
    [InlineData(240, true, "4 мин")]
    [InlineData(3900, false, "1 ч 05 мин")]
    [InlineData(3660, true, "1 ч 01 мин")]
    [InlineData(3661, true, "1 ч 02 мин")]
    [InlineData(7199, true, "2 ч 00 мин")]
    [InlineData(3600, false, "1 ч 00 мин")]
    public void Describe_words_the_time(int seconds, bool roundUp, string expected)
    {
        Assert.Equal(expected, EvolutionClock.Describe(TimeSpan.FromSeconds(seconds), roundUp));
    }

    private static EvolutionProgress Progress(int generation, int max, int size, int evaluated) => new()
    {
        Generation = generation,
        MaxGenerations = max,
        GenerationSize = size,
        EvaluatedInGeneration = evaluated
    };
}
