namespace Zephyron.Supervisor.Evolution;

/// <summary>
/// Часы эволюции для окна: сколько прошло, сколько в среднем длится замер особи и
/// сколько ещё может остаться.
/// </summary>
/// <remarks>
/// <para>
/// Замеры особей идут по очереди (движок один), поэтому промежуток между двумя
/// настоящими замерами и есть длительность замера. Первый промежуток не считается:
/// в нём — определение оператора и DPI, засевание генофонда и первый запуск движка.
/// Оценки из кэша времени почти не занимают и промежуток не растягивают.
/// </para>
/// <para>
/// Остаток — верхняя оценка: оставшиеся особи поколений и замеры финалистов по
/// средней длительности. Ранняя остановка (стагнация, порог схождения, кнопка
/// «Остановить») сокращает её, поэтому окно и говорит «не дольше».
/// </para>
/// </remarks>
public sealed class EvolutionClock
{
    /// <summary>
    /// Замеров после поколений: победитель дважды, база дважды, до трёх кандидатов
    /// доводки и проверка связки (сертификация — ещё три раунда стресс-теста).
    /// </summary>
    public const int FinalistMeasurements = 9;

    private readonly DateTimeOffset _start;
    private readonly List<TimeSpan> _gaps = [];
    private DateTimeOffset? _lastMeasurement;

    public EvolutionClock(DateTimeOffset? start = null)
    {
        _start = start ?? DateTimeOffset.UtcNow;
    }

    /// <summary>Сколько настоящих замеров отмечено.</summary>
    public int Measured => _gaps.Count + (_lastMeasurement is null ? 0 : 1);

    public TimeSpan Elapsed(DateTimeOffset now) => now > _start ? now - _start : TimeSpan.Zero;

    /// <summary>Средняя длительность замера особи; нет двух замеров — нуль.</summary>
    public TimeSpan AverageMeasurement =>
        _gaps.Count == 0 ? TimeSpan.Zero : TimeSpan.FromTicks((long)_gaps.Average(gap => gap.Ticks));

    /// <summary>Отметить настоящий замер особи (не оценку из кэша).</summary>
    public void MeasurementDone(DateTimeOffset now)
    {
        if (_lastMeasurement is { } previous && now > previous)
            _gaps.Add(now - previous);

        _lastMeasurement = now;
    }

    /// <summary>
    /// Сколько ещё может занять эволюция: оставшиеся особи текущего поколения,
    /// целиком оставшиеся поколения и замеры финалистов — по средней длительности.
    /// Нуль — оценки ещё нет (меньше двух замеров или отчёт не из поколения).
    /// </summary>
    public TimeSpan Remaining(EvolutionProgress progress)
    {
        if (_gaps.Count == 0 || progress.GenerationSize <= 0 || progress.MaxGenerations <= 0)
            return TimeSpan.Zero;

        int leftInGeneration = Math.Max(0, progress.GenerationSize - progress.EvaluatedInGeneration);
        int generationsLeft = Math.Max(0, progress.MaxGenerations - progress.Generation);
        int left = leftInGeneration + generationsLeft * progress.GenerationSize + FinalistMeasurements;

        return TimeSpan.FromTicks((long)(AverageMeasurement.Ticks * left));
    }

    /// <summary>
    /// Время словами для окна: «45 с», «12 мин 20 с», «1 ч 05 мин». Остаток показывается
    /// с запасом (<paramref name="roundUp"/>): 7 мин 05 с превращаются в «8 мин».
    /// </summary>
    public static string Describe(TimeSpan span, bool roundUp = false)
    {
        if (span <= TimeSpan.Zero)
            return "0 с";

        if (span.TotalSeconds < 60 && !roundUp)
            return $"{span.TotalSeconds:F0} с";

        if (roundUp && span.TotalSeconds < 60)
            return "1 мин";

        if (span.TotalHours < 1)
        {
            int minutes = (int)span.TotalMinutes;
            int seconds = span.Seconds;

            if (roundUp)
            {
                if (seconds > 0)
                    minutes++;

                return $"{minutes} мин";
            }

            return seconds > 0 ? $"{minutes} мин {seconds} с" : $"{minutes} мин";
        }

        int hours = (int)span.TotalHours;
        int rest = span.Minutes;

        if (roundUp && span.Seconds > 0)
        {
            rest++;

            if (rest == 60)
            {
                rest = 0;
                hours++;
            }
        }

        return $"{hours} ч {rest:00} мин";
    }
}
