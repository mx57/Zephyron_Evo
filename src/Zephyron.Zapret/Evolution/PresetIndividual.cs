namespace Zephyron.Zapret.Evolution;

/// <summary>
/// Особь-кандидат эволюционной популяции пресетов.
/// </summary>
/// <remarks>
/// Хранит геном в виде словаря: имя секции пресета -> мутируемый ген секции.
/// Первый профиль пресета лежит в голове файла, до первого <c>--new</c>, вперемешку
/// с глобальными ключами, и входит в геном под ключом <see cref="HeadKey"/>.
/// Умеет преобразовывать геном обратно в исполняемый <see cref="ZapretPreset"/>.
/// </remarks>
public sealed class PresetIndividual
{
    /// <summary>
    /// Ключ гена первого профиля пресета — того, что лежит в голове файла до первого <c>--new</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Прежде геном строился только из <see cref="ZapretPreset.Sections"/>, а голова файла
    /// целиком уходила в <see cref="ZapretPreset.GlobalArguments"/> — и первый профиль
    /// оставался вне эволюции: его шаги не мутировали и не скрещивались, хотя в голове
    /// «general … (2.0)» стоит общий профиль QUIC («Domain Quic»), а в голове «general ALT»
    /// и «Ultimate Main Riot + Valorant» — профиль видео.
    /// </para>
    /// <para>
    /// Именем профиля ключ быть не может: у головы его может не быть — <see cref="PresetReader.BuildSection"/>
    /// тогда даёт пустое имя. Ключ постоянный: по нему голова находится и в сборке, и в отчёте.
    /// </para>
    /// </remarks>
    public const string HeadKey = "(первый профиль)";

    /// <summary>Уникальный идентификатор особи.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Номер поколения, в котором особь была рождена.</summary>
    public int GenerationNumber { get; init; }

    /// <summary>
    /// Геном особи: отображение имени секции на её ген.
    /// </summary>
    public required IReadOnlyDictionary<string, PresetGene> Genes { get; init; }

    /// <summary>Итоговый балл приспособленности (0.0..1.0); NaN — особь не оценена.</summary>
    public double FitnessScore { get; set; } = double.NaN;

    /// <summary>Число успешно прошедших сетевых проб.</summary>
    public int ProbesPassed { get; set; }

    /// <summary>Общее число выполненных сетевых проб.</summary>
    public int ProbesTotal { get; set; }

    /// <summary>Средняя задержка сетевого ответа в миллисекундах.</summary>
    public long AvgLatencyMs { get; set; }

    /// <summary>Результаты последних проб по хостам: хост -> успешно.</summary>
    public IReadOnlyDictionary<string, bool> LastHostOutcomes { get; set; } = new Dictionary<string, bool>();

    /// <summary>Детали последних проб по хостам: хост -> текст ошибки/результата (для направленной мутации).</summary>
    public IReadOnlyDictionary<string, string> LastHostDetails { get; set; } = new Dictionary<string, string>();

    /// <summary>Задержка последней пробы по хостам, мс.</summary>
    public IReadOnlyDictionary<string, long> LastHostLatencies { get; set; } = new Dictionary<string, long>();

    /// <summary>Родитель A (для кроссовера).</summary>
    public Guid? ParentA { get; init; }

    /// <summary>Родитель B (для кроссовера).</summary>
    public Guid? ParentB { get; init; }

    /// <summary>Средняя скорость потоковой передачи (L7 Throughput) в КБ/с.</summary>
    public double StreamingSpeedKBps { get; set; }

    /// <summary>Была ли особь успешно оценена фитнес-функцией.</summary>
    public bool HasValidFitness => !double.IsNaN(FitnessScore);

    /// <summary>Человекочитаемая подпись фитнес-результата.</summary>
    public string FitnessLabel => HasValidFitness
        ? $"{FitnessScore:P0} ({ProbesPassed}/{ProbesTotal}, {AvgLatencyMs} мс)"
        : "не оценена";

    /// <summary>
    /// Возвращает детерминированную строку-сигнатуру генома для кэширования фитнеса.
    /// </summary>
    public string GetGenomeSignature() =>
        string.Join("##", Genes.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => $"{kv.Key}::{kv.Value.GetSignature()}"));

    /// <summary>
    /// Создает особь из существующего пресета.
    /// </summary>
    public static PresetIndividual FromPreset(ZapretPreset preset, int generation = 0)
    {
        var genes = new Dictionary<string, PresetGene>(StringComparer.OrdinalIgnoreCase);

        // Первый профиль — как в файле: в голове, до секций.
        if (HeadSection(preset) is { } head)
            genes[HeadKey] = PresetGene.FromSection(head);

        for (int i = 0; i < preset.Sections.Count; i++)
        {
            var section = preset.Sections[i];

            if (section.IsPassThrough || string.IsNullOrWhiteSpace(section.Name))
                continue;

            genes[GeneKey(preset, i)] = PresetGene.FromSection(section);
        }

        return new PresetIndividual
        {
            GenerationNumber = generation,
            Genes = genes,
        };
    }

    /// <summary>
    /// Первый профиль пресета — тот, что лежит в голове файла до первого <c>--new</c>, вперемешку
    /// с глобальными ключами (<see cref="WinwsCommandLine.SplitGlobals"/>).
    /// </summary>
    /// <returns>
    /// <c>null</c> — профиля в голове нет либо он не мутирует: <c>pass</c> (то же правило, что у секций)
    /// или ни одного шага <c>--lua-desync</c> — мутировать нечего, а добавленный шаг превратил бы
    /// профиль-фильтр в рецепт. Имени у головы может не быть, поэтому по имени её не отсекают.
    /// </returns>
    public static ZapretSection? HeadSection(ZapretPreset preset)
    {
        var (_, firstProfile) = WinwsCommandLine.SplitGlobals(preset.GlobalArguments);

        if (firstProfile.Count == 0)
            return null;

        var head = PresetReader.BuildSection(firstProfile);

        if (head.IsPassThrough || head.DesyncRecipes.Count == 0)
            return null;

        return head;
    }

    /// <summary>
    /// Голова пресета с геном первого профиля на месте; без гена в геноме — ровно как в шаблоне.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Для сборки голова — тот же профиль, что и секция, только вперемешку с глобальными ключами
    /// (<c>--lua-init</c>, <c>--blob</c>, <c>--wf-…</c>). Для <see cref="RebuildSectionArguments"/> они —
    /// «прочие» аргументы: остаются на своих местах, а шаги и ключи профиля меняются как в секции.
    /// Шагов стало больше — остаток встаёт сразу за последним шагом головы, в том же контексте
    /// <c>--payload</c>; ключей, которых в голове не было, — в конец головы: всё до первого
    /// <c>--new</c> принадлежит первому профилю, где бы ни стояло.
    /// </para>
    /// <para>
    /// Счёт «один такой ключ на профиль» ведётся по всей голове, но глобальные ключи с
    /// <c>--filter-tcp</c>, <c>--filter-udp</c> и <c>--out-range</c> не начинаются, поэтому он тот же,
    /// что и по одним ключам профиля.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> RebuildHeadArguments(ZapretPreset template, IReadOnlyDictionary<string, PresetGene> genes)
    {
        if (!genes.TryGetValue(HeadKey, out var gene))
            return template.GlobalArguments;

        return RebuildSectionArguments(new ZapretSection
        {
            Name = string.Empty,
            HostListPaths = [],
            InlineDomains = [],
            IpSetPaths = [],
            DesyncRecipes = [],
            RawArguments = template.GlobalArguments.ToList(),
        }, gene);
    }

    /// <summary>
    /// Собирает исполняемый пресет из генома на основе базового шаблона с сохранением всех специфичных флагов.
    /// Первый профиль из головы файла пересобирается тем же правилом, что и секции (<see cref="RebuildHeadArguments"/>).
    /// </summary>
    public ZapretPreset ToPreset(ZapretPreset template)
    {
        var sections = new List<ZapretSection>();

        for (int i = 0; i < template.Sections.Count; i++)
        {
            var original = template.Sections[i];

            if (original.IsPassThrough || !Genes.TryGetValue(GeneKey(template, i), out var gene))
            {
                sections.Add(original);
                continue;
            }

            var rawArgs = RebuildSectionArguments(original, gene);

            var builtSection = new ZapretSection
            {
                Name = original.Name,
                HostListPaths = original.HostListPaths,
                InlineDomains = original.InlineDomains,
                IpSetPaths = original.IpSetPaths,
                DesyncRecipes = gene.DesyncSteps,
                IsPassThrough = false,
                RawArguments = rawArgs,
            };

            sections.Add(builtSection);
        }

        return new ZapretPreset
        {
            Name = $"{template.Name} [gen-{GenerationNumber}]",
            FilePath = template.FilePath,
            Description = $"Эволюционная модификация {template.Name} (поколение {GenerationNumber})",
            BuiltinVersion = template.BuiltinVersion,
            IconColor = template.IconColor,
            GlobalArguments = RebuildHeadArguments(template, Genes),
            Sections = sections,
        };
    }

    /// <summary>
    /// Копия особи с тем же геномом и без оценок — для повторного замера.
    /// </summary>
    public static PresetIndividual FromGenome(PresetIndividual source) => new()
    {
        GenerationNumber = source.GenerationNumber,
        Genes = new Dictionary<string, PresetGene>(source.Genes, StringComparer.OrdinalIgnoreCase),
        ParentA = source.ParentA,
        ParentB = source.ParentB
    };

    /// <summary>
    /// Особь со средним двух замеров; пробитые хосты — по худшему из двух (консервативно).
    /// </summary>
    public static PresetIndividual Averaged(PresetIndividual first, PresetIndividual second) => new()
    {
        Id = first.Id,
        GenerationNumber = first.GenerationNumber,
        Genes = first.Genes,
        FitnessScore = (first.FitnessScore + second.FitnessScore) / 2,
        ProbesPassed = Math.Min(first.ProbesPassed, second.ProbesPassed),
        ProbesTotal = Math.Max(first.ProbesTotal, second.ProbesTotal),
        AvgLatencyMs = (first.AvgLatencyMs + second.AvgLatencyMs) / 2,
        StreamingSpeedKBps = Math.Max(first.StreamingSpeedKBps, second.StreamingSpeedKBps),
        LastHostOutcomes = first.LastHostOutcomes,
        LastHostDetails = first.LastHostDetails,
        LastHostLatencies = first.LastHostLatencies,
        ParentA = first.ParentA,
        ParentB = first.ParentB
    };

    /// <summary>
    /// Ключ секции в геноме: её имя; у повторённых имён — с порядковым номером (<c>#2</c>, <c>#3</c>…).
    /// </summary>
    /// <remarks>
    /// Имена в пресете повторяются: в «Ultimate Main Riot + Valorant» две секции
    /// «Discord · сайт и приложение» с разными портами и рецептами. Геном, ключом которого было имя,
    /// применял ген последней к обеим — и первая секция менялась без всякой мутации.
    /// </remarks>
    public static string GeneKey(ZapretPreset preset, int sectionIndex)
    {
        var name = preset.Sections[sectionIndex].Name;
        int occurrence = 1;

        for (int i = 0; i < sectionIndex; i++)
        {
            if (string.Equals(preset.Sections[i].Name, name, StringComparison.OrdinalIgnoreCase))
                occurrence++;
        }

        return occurrence == 1 ? name : $"{name}#{occurrence}";
    }

    /// <summary>
    /// Гармонизирует аргументы секции, обновляя мутированные гены и сохраняя кастомные фильтры.
    /// </summary>
    public static List<string> RebuildSectionArguments(ZapretSection original, PresetGene gene)
    {
        var rawArgs = new List<string>();
        bool handledOutRange = false;
        bool handledTcp = false;
        bool handledUdp = false;

        // Ключ вида «--name=value» по одному на секцию можно заменить на месте; повторённый
        // ключ позиционный (относится к следующим за ним шагам) и замене не подлежит:
        // подмена всех повторов последним значением ломала пресеты.
        int Count(string key) => original.RawArguments.Count(a => a.StartsWith(key, StringComparison.OrdinalIgnoreCase));
        bool singleOutRange = Count("--out-range=") == 1;
        bool singleTcp = Count("--filter-tcp=") == 1;
        bool singleUdp = Count("--filter-udp=") == 1;

        // Шаги десинка встают на места прежних — по порядку. --payload в winws2 позиционный:
        // относится к следующим за ним --lua-desync. Прежде новые шаги дописывались в конец
        // секции, и в пресетах «general ALT» (пара «--payload=tls_client_hello … --payload=http_req …»)
        // поддельный ClientHello оказывался после http_req и больше не отправлялся: подменялся
        // главный приём обхода, а файл выглядел правдоподобно.
        int placed = 0;
        int afterLastStep = -1;

        foreach (var arg in original.RawArguments)
        {
            if (arg.StartsWith("--lua-desync=", StringComparison.OrdinalIgnoreCase))
            {
                if (placed < gene.DesyncSteps.Count)
                {
                    rawArgs.Add($"--lua-desync={gene.DesyncSteps[placed++]}");
                    afterLastStep = rawArgs.Count;
                }

                continue;
            }

            if (arg.StartsWith("--filter-tcp=", StringComparison.OrdinalIgnoreCase))
            {
                handledTcp = true;
                rawArgs.Add(singleTcp && !string.IsNullOrWhiteSpace(gene.TcpPorts) ? $"--filter-tcp={gene.TcpPorts}" : arg);
                continue;
            }

            if (arg.StartsWith("--filter-udp=", StringComparison.OrdinalIgnoreCase))
            {
                handledUdp = true;
                rawArgs.Add(singleUdp && !string.IsNullOrWhiteSpace(gene.UdpPorts) ? $"--filter-udp={gene.UdpPorts}" : arg);
                continue;
            }

            if (arg.StartsWith("--out-range=", StringComparison.OrdinalIgnoreCase))
            {
                handledOutRange = true;
                // null — гена нет (например, после кроссовера с особью без ключа): исходный ключ остаётся.
                rawArgs.Add(singleOutRange && gene.OutRange is not null ? $"--out-range={gene.OutRange}" : arg);
                continue;
            }

            // --payload и --ipset не переписываем: payload позиционный (см. выше), ipset секция
            // не мутирует вовсе, а замена всех --ipset последним файлом снимала с пресета
            // исключения RU-адресов. Остальные аргументы (--name, --wf-raw-part, --hostlist…)
            // сохраняем как есть.
            rawArgs.Add(arg);
        }

        // Шагов стало больше, чем было мест: остаток — сразу за последним вставленным шагом,
        // в том же контексте --payload, а не в конце секции.
        if (placed < gene.DesyncSteps.Count)
        {
            var rest = gene.DesyncSteps.Skip(placed).Select(step => $"--lua-desync={step}").ToList();
            rawArgs.InsertRange(afterLastStep >= 0 ? afterLastStep : rawArgs.Count, rest);
        }

        // Ключи, которых в секции не было, появляются только когда мутация их задала:
        // прежде каждой секции дописывались --out-range=-d8, --payload и --filter-tcp,
        // и даже немутант отличался от пресета человека.
        if (!handledOutRange && gene.OutRange is not null)
            rawArgs.Add($"--out-range={gene.OutRange}");
        if (!handledTcp && !handledUdp && !string.IsNullOrWhiteSpace(gene.TcpPorts))
            rawArgs.Insert(Math.Min(1, rawArgs.Count), $"--filter-tcp={gene.TcpPorts}");
        if (!handledUdp && !string.IsNullOrWhiteSpace(gene.UdpPorts))
            rawArgs.Add($"--filter-udp={gene.UdpPorts}");

        return rawArgs;
    }
}
