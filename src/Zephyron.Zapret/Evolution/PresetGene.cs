namespace Zephyron.Zapret.Evolution;

/// <summary>
/// Вектор мутируемых генов одной секции пресета с поддержкой интеллектуальной настройки параметров.
/// </summary>
public sealed record PresetGene
{
    /// <summary>Порты <c>--filter-tcp</c>; <c>null</c> — ключ не добавляется (например, для UDP секций).</summary>
    public string? TcpPorts { get; init; } = "80,443-65535";

    /// <summary>Порты <c>--filter-udp</c>; <c>null</c> — ключ не добавляется.</summary>
    public string? UdpPorts { get; init; }

    /// <summary>Значение <c>--out-range</c>; <c>null</c> — ключа в секции нет, и он не добавляется.</summary>
    public string? OutRange { get; init; }

    /// <summary>Шаги <c>--lua-desync</c> по порядку, без ключа.</summary>
    public IReadOnlyList<string> DesyncSteps { get; init; } = [];

    /// <summary>Имена блобов <c>--blob</c> по порядку, без ключа.</summary>
    public IReadOnlyList<string> BlobRefs { get; init; } = [];

    /// <summary>Последний путь <c>--ipset</c> секции — справочно: списки адресов не мутируют.</summary>
    public string? IpSetPath { get; init; }

    /// <summary>
    /// Последнее значение <c>--payload</c> секции — справочно: ключ позиционный и
    /// командную строку не меняет (см. <see cref="PresetIndividual.RebuildSectionArguments"/>).
    /// </summary>
    public string? Payload { get; init; }

    /// <summary>
    /// Разбирает секцию пресета в ген.
    /// </summary>
    public static PresetGene FromSection(ZapretSection section)
    {
        string? outRange = null;
        string? udpPorts = null;
        string? tcpPorts = null;
        string? ipSetPath = null;
        string? payload = null;

        foreach (var arg in section.RawArguments)
        {
            if (arg.StartsWith("--out-range=", StringComparison.OrdinalIgnoreCase))
            {
                var val = arg["--out-range=".Length..].Trim();
                if (val.Length > 0)
                    outRange = val;
            }
            else if (arg.StartsWith("--filter-tcp=", StringComparison.OrdinalIgnoreCase))
            {
                var val = arg["--filter-tcp=".Length..].Trim();
                if (val.Length > 0)
                    tcpPorts = val;
            }
            else if (arg.StartsWith("--filter-udp=", StringComparison.OrdinalIgnoreCase))
            {
                var val = arg["--filter-udp=".Length..].Trim();
                if (val.Length > 0)
                    udpPorts = val;
            }
            else if (arg.StartsWith("--ipset=", StringComparison.OrdinalIgnoreCase))
            {
                var val = arg["--ipset=".Length..].Trim();
                if (val.Length > 0)
                    ipSetPath = val;
            }
            else if (arg.StartsWith("--payload=", StringComparison.OrdinalIgnoreCase))
            {
                var val = arg["--payload=".Length..].Trim();
                if (val.Length > 0)
                    payload = val;
            }
        }

        // Секции без фильтров ловят всё, что пропустил --wf-*; дописанный ей
        // --filter-tcp=80,443-65535 сузил бы охват (QUIC и порты вне списка выпали),
        // и даже немутант отличался бы от пресета человека. Оба null — ключей нет.
        return new PresetGene
        {
            TcpPorts = tcpPorts,
            UdpPorts = udpPorts,
            OutRange = outRange,
            DesyncSteps = section.DesyncRecipes.ToList(),
            BlobRefs = [],
            IpSetPath = ipSetPath,
            Payload = payload,
        };
    }

    /// <summary>
    /// Интеллектуальная семантическая мутация гена с учётом контекста сервиса.
    /// </summary>
    public PresetGene Mutate(GenePool pool, Random rng, string? sectionName = null)
    {
        // Секции-исключения (pass) неприкосновенны — их мутация сломает доступ к RU-сервисам
        if (DesyncSteps.Count == 1 && string.Equals(DesyncSteps[0], "pass", StringComparison.OrdinalIgnoreCase))
            return this;

        int roll = rng.Next(6);
        return roll switch
        {
            0 => MutateDesyncSteps(pool, rng, sectionName),
            1 => MutateStepParameters(pool, rng),
            2 => MutateBlobRef(pool, rng, sectionName),
            3 => MutateOutRange(pool, rng),
            4 => MutateAddOrRemoveStep(pool, rng),
            _ => MutateRepeats(rng)
        };
    }

    /// <summary>
    /// Направленная мутация с учётом причины сетевого сбоя (RST/TLS Alert, Throttling, Timeout).
    /// </summary>
    public PresetGene MutateWithHint(GenePool pool, Random rng, string? sectionName = null, string? failureDetail = null)
    {
        if (DesyncSteps.Count == 1 && string.Equals(DesyncSteps[0], "pass", StringComparison.OrdinalIgnoreCase))
            return this;

        if (string.IsNullOrWhiteSpace(failureDetail))
            return Mutate(pool, rng, sectionName);

        var d = failureDetail.ToLowerInvariant();
        if (d.Contains("tls") || d.Contains("rst") || d.Contains("сброс") || d.Contains("alert"))
        {
            return rng.Next(3) switch
            {
                0 => MutateStepParameters(pool, rng),
                1 => MutateBlobRef(pool, rng, sectionName),
                _ => MutateDesyncSteps(pool, rng, sectionName)
            };
        }

        if (d.Contains("замедл") || d.Contains("throttl") || d.Contains("скорость"))
        {
            return rng.Next(2) == 0
                ? MutateStepParameters(pool, rng)
                : MutateOutRange(pool, rng);
        }

        if (d.Contains("таймаут") || d.Contains("timeout"))
        {
            return rng.Next(3) switch
            {
                0 => MutateDesyncSteps(pool, rng, sectionName),
                1 => MutateAddOrRemoveStep(pool, rng),
                _ => MutateRepeats(rng)
            };
        }

        return Mutate(pool, rng, sectionName);
    }

    /// <summary>
    /// Локальный поиск (микро-калибровка) параметров для финальной максимизации эффективности.
    /// </summary>
    public PresetGene FineTune(GenePool pool, Random rng)
    {
        // Секции-исключения (pass) не трогаем
        if (DesyncSteps.Count == 1 && string.Equals(DesyncSteps[0], "pass", StringComparison.OrdinalIgnoreCase))
            return this;

        // Не меняем сам рецепт, но оптимизируем out-range, repeats и позиции разреза
        var tuned = MutateOutRange(pool, rng);
        if (tuned.DesyncSteps.Count > 0)
            tuned = tuned.MutateStepParameters(pool, rng);

        return tuned;
    }

    private PresetGene MutateDesyncSteps(GenePool pool, Random rng, string? sectionName)
    {
        var candidatePool = pool.GetRecipesForSection(sectionName);
        if (candidatePool.Count == 0)
            return this;

        // Выбираем рецепт из специализированного пула для этого типа сервиса
        var chosenSteps = candidatePool[rng.Next(candidatePool.Count)].ToList();

        // Если известно имя хоста секции — адаптируем блоб в новом рецепте (только объявленным шаблоном)
        if (!string.IsNullOrEmpty(sectionName) && pool.GetRecommendedBlobForHost(sectionName, rng) is { } recommendedBlob)
        {
            for (int i = 0; i < chosenSteps.Count; i++)
            {
                if (chosenSteps[i].Contains("blob="))
                {
                    chosenSteps[i] = ReplaceParam(chosenSteps[i], "blob", recommendedBlob);
                }
                if (chosenSteps[i].Contains("seqovl_pattern="))
                {
                    chosenSteps[i] = ReplaceParam(chosenSteps[i], "seqovl_pattern", recommendedBlob);
                }
            }
        }

        return this with { DesyncSteps = chosenSteps };
    }

    private PresetGene MutateStepParameters(GenePool pool, Random rng)
    {
        if (DesyncSteps.Count == 0)
            return this;

        int stepIdx = rng.Next(DesyncSteps.Count);
        string step = DesyncSteps[stepIdx];

        // 1. Мутация pos=...
        if (step.Contains("pos="))
        {
            var newPos = pool.SmartSplitPositions[rng.Next(pool.SmartSplitPositions.Count)];
            step = ReplaceParam(step, "pos", newPos);
        }

        // 2. Мутация seqovl=...
        if (step.Contains("seqovl="))
        {
            var newOvl = pool.SmartSeqOverlaps[rng.Next(pool.SmartSeqOverlaps.Count)];
            step = ReplaceParam(step, "seqovl", newOvl.ToString());
        }

        // 3. Мутация repeats=...
        if (step.Contains("repeats="))
        {
            int newRep = rng.Next(2, 6);
            step = ReplaceParam(step, "repeats", newRep.ToString());
        }

        var newSteps = DesyncSteps.ToList();
        newSteps[stepIdx] = step;
        return this with { DesyncSteps = newSteps };
    }

    private PresetGene MutateBlobRef(GenePool pool, Random rng, string? sectionName)
    {
        string? blob = !string.IsNullOrEmpty(sectionName)
            ? pool.GetRecommendedBlobForHost(sectionName, rng)
            : pool.KnownBlobs.Count > 0 ? pool.KnownBlobs[rng.Next(pool.KnownBlobs.Count)] : null;

        // Подставить нечего: необъявленный образец не поднял бы движок.
        if (blob is null)
            return this;

        // Если в шагах есть упоминание блоба, синхронизируем его
        var updatedSteps = DesyncSteps.Select(step =>
        {
            var s = step;
            if (s.Contains("blob="))
                s = ReplaceParam(s, "blob", blob);
            if (s.Contains("seqovl_pattern="))
                s = ReplaceParam(s, "seqovl_pattern", blob);
            return s;
        }).ToList();

        var newBlobs = BlobRefs.Count == 0 ? (IReadOnlyList<string>)[blob] : [blob];
        return this with { BlobRefs = newBlobs, DesyncSteps = updatedSteps };
    }

    private PresetGene MutateOutRange(GenePool pool, Random rng)
    {
        int idx = -1;
        for (int i = 0; i < pool.OutRanges.Count; i++)
        {
            if (string.Equals(pool.OutRanges[i], OutRange, StringComparison.OrdinalIgnoreCase))
            {
                idx = i;
                break;
            }
        }

        if (idx < 0)
            return this with { OutRange = pool.OutRanges[rng.Next(pool.OutRanges.Count)] };

        int delta = rng.Next(2) == 0 ? -1 : 1;
        int next = Math.Clamp(idx + delta, 0, pool.OutRanges.Count - 1);
        return this with { OutRange = pool.OutRanges[next] };
    }

    private PresetGene MutateAddOrRemoveStep(GenePool pool, Random rng)
    {
        if (DesyncSteps.Count == 0 || (DesyncSteps.Count < 4 && rng.Next(2) == 0))
        {
            if (pool.KnownRecipeSteps.Count == 0)
                return this;

            var bucket = pool.KnownRecipeSteps[rng.Next(pool.KnownRecipeSteps.Count)];
            var step = bucket[rng.Next(bucket.Count)];
            return this with { DesyncSteps = [.. DesyncSteps, step] };
        }
        else
        {
            int remove = rng.Next(DesyncSteps.Count);
            var newSteps = DesyncSteps.Where((_, i) => i != remove).ToList();
            return this with { DesyncSteps = newSteps };
        }
    }

    /// <summary>
    /// Мутация числа повторов: шаг с <c>repeats=N</c> меняет его на единицу.
    /// </summary>
    /// <remarks>
    /// Прежде повторы жили отдельным геном, которого командная строка не видела:
    /// особь с «другими» повторами запускалась той же строкой, что и родитель, —
    /// сигнатуры расходились, кэш промахивался, и часть популяции была клонами.
    /// </remarks>
    private PresetGene MutateRepeats(Random rng)
    {
        var carriers = Enumerable.Range(0, DesyncSteps.Count)
            .Where(i => DesyncSteps[i].Contains("repeats=", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (carriers.Count == 0)
            return this;

        int index = carriers[rng.Next(carriers.Count)];
        string step = DesyncSteps[index];
        int current = 1;

        foreach (var part in step.Split(':', StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith("repeats=", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(part["repeats=".Length..], out int parsed))
            {
                current = parsed;
                break;
            }
        }

        int delta = rng.Next(2) == 0 ? -1 : 1;
        int next = Math.Clamp(current + delta, 1, 12);
        var steps = DesyncSteps.ToList();
        steps[index] = ReplaceParam(step, "repeats", next.ToString());
        return this with { DesyncSteps = steps };
    }

    private static string ReplaceParam(string step, string paramName, string newValue)
    {
        var parts = step.Split(':').ToList();
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].StartsWith($"{paramName}=", StringComparison.OrdinalIgnoreCase))
            {
                parts[i] = $"{paramName}={newValue}";
                return string.Join(':', parts);
            }
        }
        return step;
    }

    /// <summary>
    /// Кроссовер двух генов с согласованным наследованием портов протоколов.
    /// </summary>
    public static PresetGene Crossover(PresetGene a, PresetGene b, Random rng)
    {
        bool takePortsFromA = rng.Next(2) == 0;
        return new()
        {
            TcpPorts    = takePortsFromA ? a.TcpPorts : b.TcpPorts,
            UdpPorts    = takePortsFromA ? a.UdpPorts : b.UdpPorts,
            OutRange    = rng.Next(2) == 0 ? a.OutRange    : b.OutRange,
            DesyncSteps = rng.Next(2) == 0 ? a.DesyncSteps : b.DesyncSteps,
            BlobRefs    = rng.Next(2) == 0 ? a.BlobRefs    : b.BlobRefs,
            IpSetPath   = rng.Next(2) == 0 ? a.IpSetPath   : b.IpSetPath,
            Payload     = rng.Next(2) == 0 ? a.Payload     : b.Payload,
        };
    }

    /// <summary>
    /// Возвращает детерминированную строку-сигнатуру гена для кэширования фитнеса.
    /// </summary>
    public string GetSignature() =>
        $"{TcpPorts}|{UdpPorts}|{OutRange}|{string.Join(';', DesyncSteps)}";
}
