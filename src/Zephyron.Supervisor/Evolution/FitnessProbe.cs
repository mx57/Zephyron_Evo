using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;

namespace Zephyron.Supervisor.Evolution;

/// <summary>
/// Оценивает приспособленность особи пресета через запуск winws2 и реальные сетевые TLS-пробы.
/// </summary>
public sealed class FitnessProbe : IFitnessProbe
{
    private static readonly SemaphoreSlim WinwsProcessLock = new(1, 1);
    private readonly string _zapretRoot;
    private readonly string _winwsPath;

    public string ZapretRoot => _zapretRoot;
    public string WinwsPath => _winwsPath;

    public FitnessProbe(string zapretRoot, string? winwsPath = null)
    {
        _zapretRoot = zapretRoot;
        _winwsPath = ResolveWinwsPath(zapretRoot, winwsPath);
    }

    /// <summary>
    /// Выполняет одиночную проверку доступности хоста через TLS-рукопожатие.
    /// </summary>
    public async Task<ProbeOutcome> ProbeHostAsync(string host, int timeoutSeconds = 4, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            var address = await RecipeTrial.AddressForAsync(host, cts.Token);
            if (address is null)
            {
                return new ProbeOutcome
                {
                    Success = false,
                    LatencyMs = sw.ElapsedMilliseconds,
                    Detail = "DNS не разрешил имя хоста"
                };
            }

            var flow = await RecipeTrial.OpensAsync(host, address, cts.Token);
            sw.Stop();

            return new ProbeOutcome
            {
                Success = flow.Passed && !flow.Stub,
                LatencyMs = sw.ElapsedMilliseconds,
                Detail = flow.Ending
            };
        }
        catch (OperationCanceledException)
        {
            return new ProbeOutcome
            {
                Success = false,
                LatencyMs = sw.ElapsedMilliseconds,
                Detail = "Таймаут подключения"
            };
        }
        catch (Exception ex)
        {
            return new ProbeOutcome
            {
                Success = false,
                LatencyMs = sw.ElapsedMilliseconds,
                Detail = RecipeTrial.Short(ex)
            };
        }
    }

    private static string ResolveWinwsPath(string zapretRoot, string? explicitPath)
    {
        if (!string.IsNullOrEmpty(explicitPath) && File.Exists(explicitPath))
            return Path.GetFullPath(explicitPath);

        var fullRoot = Path.GetFullPath(zapretRoot);
        string[] directCandidates =
        [
            Path.Combine(fullRoot, "exe", "winws2.exe"),
            Path.Combine(fullRoot, "winws2.exe"),
            Path.Combine(fullRoot, "exe", "winws.exe"),
            Path.Combine(fullRoot, "bin", "winws.exe"),
        ];

        foreach (var c in directCandidates)
        {
            if (File.Exists(c))
                return c;
        }

        // Поиск вверх по каталогам (для тестов, IDE и корня репозитория)
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string[] searchCandidates =
            [
                Path.Combine(dir.FullName, "dist", "Zephyron", "engines", "zapret", "exe", "winws2.exe"),
                Path.Combine(dir.FullName, "build", "engines", "zapret", "exe", "winws2.exe"),
                Path.Combine(dir.FullName, "tools", "winws2.exe")
            ];

            foreach (var sc in searchCandidates)
            {
                if (File.Exists(sc))
                    return sc;
            }

            dir = dir.Parent;
        }

        return directCandidates[0];
    }

    /// <summary>
    /// Оценивает особь: формирует пресет из генома, запускает с ним изолированный процесс winws2,
    /// выполняет параллельные сетевые пробы и рассчитывает фитнес-балл.
    /// </summary>
    public async Task<FitnessResult> EvaluateAsync(
        PresetIndividual individual,
        ZapretPreset templatePreset,
        EvolutionSettings settings,
        CancellationToken ct)
    {
        var preset = individual.ToPreset(templatePreset);
        var arguments = new List<string>(WinwsCommandLine.Build(preset));

        // Устанавливаем изолирующий высокий приоритет WinDivert для тестового экземпляра
        if (!arguments.Any(a => a.StartsWith("--wf-priority", StringComparison.OrdinalIgnoreCase)))
        {
            arguments.Insert(0, "--wf-priority=1000");
        }
        if (!arguments.Any(a => a.StartsWith("--wf-dup-check", StringComparison.OrdinalIgnoreCase)))
        {
            arguments.Insert(0, "--wf-dup-check=0");
        }

        // Если бинарник winws не существует или нет прав — эмулируем безопасный провал
        if (!File.Exists(_winwsPath))
        {
            var fallback = new Dictionary<string, ProbeOutcome>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in settings.TargetHosts)
            {
                fallback[h] = new ProbeOutcome
                {
                    Success = false,
                    LatencyMs = 0,
                    Detail = "winws.exe не найден"
                };
            }

            return new FitnessResult
            {
                Score = 0.0,
                Passed = 0,
                Total = settings.TargetHosts.Count,
                AvgLatencyMs = 0,
                StreamingSpeedKBps = 0.0,
                DiscordVoicePassed = false,
                HostResults = fallback,
                EngineFailed = true,
                EngineFailure = "winws2 не найден"
            };
        }

        await WinwsProcessLock.WaitAsync(ct);
        try
        {
            var outcomes = new ConcurrentDictionary<string, ProbeOutcome>(StringComparer.OrdinalIgnoreCase);
            var latencies = new ConcurrentBag<long>();
            var throughputScores = new ConcurrentBag<double>();
            var voiceScores = new ConcurrentBag<double>();
            var rawSpeeds = new ConcurrentBag<double>();
            var resolvedTargets = new ConcurrentDictionary<string, IPAddress>(StringComparer.OrdinalIgnoreCase);
            bool canaryBroken = false;

            // Запускаем winws2 с конфигурацией данной особи
            string? launchError = await RecipeTrial.WithWinwsAsync(
                _winwsPath,
                _zapretRoot,
                arguments,
                async () =>
                {
                    // Фаза 1: Параллельная L4/TLS проверка всех целевых хостов
                    var hostTasks = settings.TargetHosts.Select(async host =>
                    {
                        if (ct.IsCancellationRequested)
                            return;

                        var sw = Stopwatch.StartNew();
                        try
                        {
                            using var hostCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            int effectiveTimeoutSeconds = (host.Contains("googlevideo", StringComparison.OrdinalIgnoreCase) ||
                                                           host.Contains("youtube", StringComparison.OrdinalIgnoreCase) ||
                                                           host.Contains("twitch", StringComparison.OrdinalIgnoreCase))
                                ? Math.Max(settings.ProbeTimeoutSeconds, 5)
                                : Math.Max(settings.ProbeTimeoutSeconds, 3);
                            hostCts.CancelAfter(TimeSpan.FromSeconds(effectiveTimeoutSeconds));

                            var address = await RecipeTrial.AddressForAsync(host, hostCts.Token);
                            if (address is null)
                            {
                                outcomes[host] = new ProbeOutcome
                                {
                                    Success = false,
                                    LatencyMs = sw.ElapsedMilliseconds,
                                    Detail = "DNS не разрешил имя"
                                };
                                return;
                            }

                            var flow = await RecipeTrial.OpensAsync(host, address, hostCts.Token);
                            sw.Stop();

                            bool success = flow.Passed && !flow.Stub;
                            if (success)
                            {
                                latencies.Add(sw.ElapsedMilliseconds);
                                resolvedTargets[host] = address;
                            }

                            outcomes[host] = new ProbeOutcome
                            {
                                Success = success,
                                LatencyMs = sw.ElapsedMilliseconds,
                                Detail = flow.Ending
                            };
                        }
                        catch (Exception ex)
                        {
                            sw.Stop();
                            outcomes[host] = new ProbeOutcome
                            {
                                Success = false,
                                LatencyMs = sw.ElapsedMilliseconds,
                                Detail = RecipeTrial.Short(ex)
                            };
                        }
                    });

                    // Канареечная проверка RU-хостов (параллельно, чтобы не терять время)
                    Task? canaryTask = null;
                    if (settings.EnableCanaryCheck && settings.CanaryHosts.Count > 0)
                    {
                        canaryTask = Task.WhenAll(settings.CanaryHosts.Select(async canaryHost =>
                        {
                            try
                            {
                                using var cCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                cCts.CancelAfter(TimeSpan.FromSeconds(3));
                                var addr = await RecipeTrial.AddressForAsync(canaryHost, cCts.Token);
                                if (addr is null)
                                    return;
                                var flow = await RecipeTrial.OpensAsync(canaryHost, addr, cCts.Token);
                                if (!flow.Passed || flow.Stub)
                                    canaryBroken = true;
                            }
                            catch
                            {
                                canaryBroken = true;
                            }
                        }));
                    }

                    await Task.WhenAll(hostTasks);
                    if (canaryTask is not null)
                        await canaryTask;

                    // Фаза 2 (Ранняя отсечка слабых особей): L7 Throughput и Discord Voice запускаем только
                    // если пробито не менее половины целевых хостов. Скорость потока — только финалистам
                    // (SkipThroughputProbe = false): в поколениях она не меряется — пять секунд
                    // на видеохост и шум, решавший выбор между особями с равным числом хостов.
                    int tlsPassed = outcomes.Values.Count(o => o.Success);
                    bool measureThroughput = !settings.SkipThroughputProbe;

                    if (tlsPassed >= Math.Max(1, settings.TargetHosts.Count / 2) && !ct.IsCancellationRequested)
                    {
                        var phase2Tasks = resolvedTargets.Select(async kvp =>
                        {
                            var host = kvp.Key;
                            var address = kvp.Value;

                            if (measureThroughput &&
                                (host.Contains("googlevideo", StringComparison.OrdinalIgnoreCase) ||
                                 host.Contains("youtube", StringComparison.OrdinalIgnoreCase) ||
                                 host.Contains("twitch", StringComparison.OrdinalIgnoreCase)))
                            {
                                try
                                {
                                    using var l7Cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                    l7Cts.CancelAfter(TimeSpan.FromSeconds(5));
                                    var speedRes = await L7ThroughputProbe.MeasureBestSpeedAsync(host, address, 4, l7Cts.Token);
                                    if (speedRes.Success)
                                    {
                                        throughputScores.Add(Math.Min(1.0, speedRes.SpeedKBps / 1200.0));
                                        rawSpeeds.Add(speedRes.SpeedKBps);
                                        if (outcomes.TryGetValue(host, out var existing))
                                            outcomes[host] = existing with { Detail = $"{existing.Detail} · {speedRes.Detail}" };
                                    }
                                    else if (speedRes.IsThrottled)
                                    {
                                        throughputScores.Add(0.25);
                                        rawSpeeds.Add(speedRes.SpeedKBps);
                                        if (outcomes.TryGetValue(host, out var existing))
                                            outcomes[host] = existing with { Detail = $"{existing.Detail} · ⚠ {speedRes.Detail}" };
                                    }
                                }
                                catch
                                {
                                    throughputScores.Add(0.5);
                                }
                            }
                            else if (host.Contains("discord", StringComparison.OrdinalIgnoreCase))
                            {
                                try
                                {
                                    var voiceRes = await DiscordVoiceProbe.TestVoiceUdpAsync(800, ct);
                                    if (voiceRes.Success)
                                    {
                                        voiceScores.Add(1.0);
                                        if (outcomes.TryGetValue(host, out var existing))
                                            outcomes[host] = existing with { Detail = $"{existing.Detail} · Voice UDP ✔" };
                                    }
                                    else
                                    {
                                        voiceScores.Add(0.0);
                                        if (outcomes.TryGetValue(host, out var existing))
                                            outcomes[host] = existing with { Detail = $"{existing.Detail} · Voice UDP ✖" };
                                    }
                                }
                                catch
                                {
                                    voiceScores.Add(0.5);
                                }
                            }
                        });

                        await Task.WhenAll(phase2Tasks);
                    }
                },
                ct);

            if (launchError is not null)
            {
                // Ошибка запуска WinDivert или процесса
                foreach (var h in settings.TargetHosts)
                {
                    outcomes[h] = new ProbeOutcome
                    {
                        Success = false,
                        LatencyMs = 0,
                        Detail = launchError
                    };
                }
            }

            int passed = outcomes.Values.Count(o => o.Success);
            int total = settings.TargetHosts.Count;
            long avgLatency = latencies.Count > 0 ? (long)latencies.Average() : 2000;
            double maxSpeed = rawSpeeds.Count > 0 ? rawSpeeds.Max() : 0.0;
            bool voicePassed = voiceScores.Any(v => v >= 0.9);

            // Компонент без замера не тянет балл вниз константой, а выходит из суммы:
            // его вес делится между остальными, и особь без замера скорости может набрать
            // те же 100 %, что и с замером, — иначе порог схождения в поколениях был бы недостижим.
            bool speedMeasured = throughputScores.Count > 0;
            bool voiceMeasured = voiceScores.Count > 0;

            double speedBonus = speedMeasured ? throughputScores.Average() : 0.5;
            double voiceBonus = voiceMeasured ? voiceScores.Average() : 0.5;
            int totalSteps = individual.Genes.Values.Sum(g => g.DesyncSteps.Count);

            double score = ComputeFitnessScore(
                passed, total, avgLatency, speedBonus, voiceBonus, totalSteps,
                settings.OptimizationProfile, canaryBroken && passed > 0, speedMeasured, voiceMeasured);

            individual.StreamingSpeedKBps = maxSpeed;

            return new FitnessResult
            {
                Score = score,
                Passed = passed,
                Total = total,
                AvgLatencyMs = avgLatency,
                StreamingSpeedKBps = maxSpeed,
                DiscordVoicePassed = voicePassed,
                CanaryBroken = canaryBroken && passed > 0,
                HostResults = outcomes,
                EngineFailed = launchError is not null,
                EngineFailure = launchError
            };
        }
        catch (Exception ex)
        {
            var fallbackOutcomes = new Dictionary<string, ProbeOutcome>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in settings.TargetHosts)
            {
                fallbackOutcomes[h] = new ProbeOutcome
                {
                    Success = false,
                    LatencyMs = 0,
                    Detail = RecipeTrial.Short(ex)
                };
            }

            return new FitnessResult
            {
                Score = 0.0,
                Passed = 0,
                Total = settings.TargetHosts.Count,
                AvgLatencyMs = 0,
                StreamingSpeedKBps = 0.0,
                DiscordVoicePassed = false,
                HostResults = fallbackOutcomes,
                EngineFailed = true,
                EngineFailure = RecipeTrial.Short(ex)
            };
        }
        finally
        {
            WinwsProcessLock.Release();
        }
    }

    /// <summary>
    /// Вычисляет итоговый балл приспособленности с учётом выбранного профиля оптимизации и канареечного штрафа.
    /// </summary>
    /// <param name="speedMeasured">Мерялась ли скорость потока; нет — компонент выходит из суммы, а его вес делится между остальными.</param>
    /// <param name="voiceMeasured">Мерялся ли голосовой UDP; нет — то же самое.</param>
    /// <remarks>
    /// Когда все компоненты измерены, формула в точности прежняя. Особь без замера скорости
    /// (поколения) прежде получала за неё нейтральные 0,5: все особи одинаково, но идеальный
    /// кандидат набирал лишь около 85 %, и порог схождения 92 % не срабатывал никогда.
    /// </remarks>
    public static double ComputeFitnessScore(
        int passed,
        int total,
        long avgLatency,
        double speedBonus,
        double voiceBonus,
        int totalSteps,
        EvolutionOptimizationProfile profile,
        bool canaryBroken,
        bool speedMeasured = true,
        bool voiceMeasured = true)
    {
        double passRatio = total > 0 ? (double)passed / total : 0.0;
        double latencyBonus = Math.Clamp(1.0 - (Math.Max(0, avgLatency - 50) / 1450.0), 0.0, 1.0);
        double efficiencyBonus = Math.Max(0.0, 1.0 - (totalSteps / 25.0));

        var (wPass, wSpeed, wVoice, wLat, wEff) = profile switch
        {
            EvolutionOptimizationProfile.MaxStreaming => (0.45, 0.35, 0.05, 0.10, 0.05),
            EvolutionOptimizationProfile.LowLatencyGaming => (0.45, 0.10, 0.20, 0.20, 0.05),
            _ => (0.55, 0.20, 0.10, 0.10, 0.05),
        };

        double weightSum = wPass + wLat + wEff + (speedMeasured ? wSpeed : 0.0) + (voiceMeasured ? wVoice : 0.0);

        double score = (wPass * passRatio
                     + (speedMeasured ? wSpeed * speedBonus : 0.0)
                     + (voiceMeasured ? wVoice * voiceBonus : 0.0)
                     + wLat * latencyBonus
                     + wEff * efficiencyBonus) / weightSum;

        if (canaryBroken)
            score *= 0.70;

        return Math.Round(Math.Clamp(score, 0.0, 1.0), 3);
    }

    /// <summary>
    /// Комплексная проверка работы стратегий в связке (Cross-Service Synergy):
    /// проверяет отсутствие взаимных коллизий между сервисами при одновременной работе пресета.
    /// </summary>
    public async Task<CrossServiceSynergyResult> VerifySynergyAsync(
        PresetIndividual individual,
        ZapretPreset templatePreset,
        EvolutionSettings settings,
        CancellationToken ct)
    {
        var preset = individual.ToPreset(templatePreset);
        var arguments = new List<string>(WinwsCommandLine.Build(preset));
        if (!arguments.Any(a => a.StartsWith("--wf-priority", StringComparison.OrdinalIgnoreCase)))
            arguments.Insert(0, "--wf-priority=1000");
        if (!arguments.Any(a => a.StartsWith("--wf-dup-check", StringComparison.OrdinalIgnoreCase)))
            arguments.Insert(0, "--wf-dup-check=0");

        var statuses = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int passed = 0;
        var hosts = settings.TargetHosts;

        if (!File.Exists(_winwsPath))
        {
            return new CrossServiceSynergyResult
            {
                IsAllPassed = false,
                PassedCount = 0,
                TotalCount = hosts.Count,
                SynergyScore = 0.0,
                Verdict = "Верификация в связке невозможна: бинарник winws не найден"
            };
        }

        await WinwsProcessLock.WaitAsync(ct);
        try
        {
            string? launchError = await RecipeTrial.WithWinwsAsync(
                _winwsPath,
                _zapretRoot,
                arguments,
                async () =>
                {
                    // Проверяем устойчивость связки параллельно по всем хостам: выполняем 2 раунда сетевых запросов
                    var hostTasks = hosts.Select(async host =>
                    {
                        if (ct.IsCancellationRequested)
                            return;

                        int successRounds = 0;
                        long totalLat = 0;

                        for (int round = 0; round < 2; round++)
                        {
                            var sw = Stopwatch.StartNew();
                            try
                            {
                                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                cts.CancelAfter(TimeSpan.FromSeconds(settings.ProbeTimeoutSeconds));

                                var addr = await RecipeTrial.AddressForAsync(host, cts.Token);
                                if (addr is null)
                                    continue;

                                var flow = await RecipeTrial.OpensAsync(host, addr, cts.Token);
                                sw.Stop();

                                if (flow.Passed && !flow.Stub)
                                {
                                    successRounds++;
                                    totalLat += sw.ElapsedMilliseconds;
                                }
                            }
                            catch
                            {
                                // Игнорируем единичный сбой раунда
                            }
                        }

                        if (successRounds > 0)
                        {
                            Interlocked.Increment(ref passed);
                            long avg = totalLat / successRounds;
                            statuses[host] = $"Стабильно ({avg} мс, {successRounds}/2)";
                        }
                        else
                        {
                            statuses[host] = "Блокируется DPI / Таймаут";
                        }
                    });

                    await Task.WhenAll(hostTasks);
                },
                ct);

            if (launchError != null)
            {
                return new CrossServiceSynergyResult
                {
                    IsAllPassed = false,
                    PassedCount = 0,
                    TotalCount = hosts.Count,
                    SynergyScore = 0.0,
                    Verdict = $"Ошибка запуска движка: {launchError}"
                };
            }
        }
        catch (Exception ex)
        {
            return new CrossServiceSynergyResult
            {
                IsAllPassed = false,
                PassedCount = 0,
                TotalCount = hosts.Count,
                SynergyScore = 0.0,
                Verdict = $"Сбой верификации: {RecipeTrial.Short(ex)}"
            };
        }
        finally
        {
            WinwsProcessLock.Release();
        }

        double synergyRatio = hosts.Count > 0 ? (double)passed / hosts.Count : 0.0;
        string verdict = synergyRatio >= 0.95
            ? "Отличная синергия связки: все ключевые сервисы работают стабильно и бесконфликтно."
            : synergyRatio >= 0.65
                ? $"Частичная синергия: {passed}/{hosts.Count} сервисов работают стабильно."
                : $"Слабая связка ({passed}/{hosts.Count}): рекомендуется продолжить эволюцию.";

        return new CrossServiceSynergyResult
        {
            IsAllPassed = passed == hosts.Count,
            PassedCount = passed,
            TotalCount = hosts.Count,
            SynergyScore = Math.Round(synergyRatio, 2),
            HostStatuses = statuses,
            Verdict = verdict
        };
    }
}
