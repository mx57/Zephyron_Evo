namespace Zephyron.Zapret.Evolution;

/// <summary>
/// Что пресет может исполнить: приёмы, которые подключил его <c>--lua-init</c>, и образцы,
/// которые объявлены его <c>--blob</c>.
/// </summary>
/// <remarks>
/// Нужно до запуска: на неизвестный приём winws2 отвечает «desync function does not
/// exist» и не поднимается вовсе, а на необъявленный образец — так же (см.
/// <see cref="LuaModules"/>). Проверено на поставке 02.01: <c>ipfrag2</c> не знает
/// ни один модуль, <c>white_sandwich</c> живёт только в zapret-16kb.lua, который не
/// подключает ни один из 81 пресета, а образцы teamspeak и steam-chat объявляют 10
/// из 81. Такие кандидаты гасят движок на старте и получают ноль — и эволюция
/// тратит на них поколение за поколением, не находя улучшений.
/// </remarks>
public sealed record GenePoolCapabilities(
    IReadOnlySet<string> Functions,
    IReadOnlySet<string> Blobs)
{
    public static GenePoolCapabilities Of(ZapretPreset preset, IReadOnlyDictionary<string, string>? providers)
    {
        var blobs = LuaModules.BlobsOf(preset);
        var functions = new HashSet<string>(StringComparer.Ordinal);

        // Приёмы, которые пресет уже применяет, работоспособны по построению — что бы ни
        // насчитал разбор модулей.
        foreach (var step in OwnSteps(preset))
            functions.Add(Head(step));

        if (providers is { Count: > 0 })
        {
            var declared = LuaModules.DeclaredBy(preset);

            foreach (var (name, module) in providers)
            {
                if (declared.Contains(module))
                    functions.Add(name);
            }
        }

        return new GenePoolCapabilities(functions, blobs);
    }

    /// <summary>Шаги <c>--lua-desync</c>, которые пресет применяет сам, — включая первый профиль из головы.</summary>
    public static IEnumerable<string> OwnSteps(ZapretPreset preset)
    {
        const string key = "--lua-desync=";

        IEnumerable<string> Steps(IEnumerable<string> arguments) =>
            arguments.Where(a => a.StartsWith(key, StringComparison.OrdinalIgnoreCase))
                .Select(a => a[key.Length..].Trim())
                .Where(a => a.Length > 0);

        foreach (var step in Steps(preset.GlobalArguments))
            yield return step;

        foreach (var section in preset.Sections)
        {
            foreach (var step in Steps(section.RawArguments))
                yield return step;
        }
    }

    /// <summary>Один шаг пресет исполнит: приём подключён, образцы объявлены.</summary>
    public bool Runs(string step)
    {
        if (!Functions.Contains(Head(step)))
            return false;

        foreach (var blob in BlobsOf(step))
        {
            if (!Blobs.Contains(blob))
                return false;
        }

        return true;
    }

    /// <summary>Весь рецепт пресет исполнит.</summary>
    public bool Runs(IReadOnlyList<string> steps)
    {
        foreach (var step in steps)
        {
            if (!Runs(step))
                return false;
        }

        return true;
    }

    /// <summary>Имя приёма — до первого двоеточия.</summary>
    public static string Head(string step)
    {
        int colon = step.IndexOf(':');
        return (colon < 0 ? step : step[..colon]).Trim();
    }

    /// <summary>Образцы, на которые шаг ссылается по имени; шестнадцатеричные —.inline, их не проверяем.</summary>
    public static IEnumerable<string> BlobsOf(string step)
    {
        foreach (var part in step.Split(':'))
        {
            string? value = null;

            if (part.StartsWith("blob=", StringComparison.Ordinal))
                value = part["blob=".Length..];
            else if (part.StartsWith("seqovl_pattern=", StringComparison.Ordinal))
                value = part["seqovl_pattern=".Length..];

            if (value is { Length: > 0 } && !value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                yield return value;
        }
    }
}

/// <summary>
/// Пространство допустимых значений генов и интеллектуальная база синергетических стратегий десинхронизации.
/// </summary>
public sealed class GenePool
{
    /// <summary>Все уникальные наборы шагов десинка, которые пресет-шаблон способен исполнить.</summary>
    public IReadOnlyList<IReadOnlyList<string>> KnownRecipeSteps { get; init; } = [];

    /// <summary>
    /// Образцы <c>--blob</c>, которые пресет объявил и которые можно подставлять в рецепты.
    /// </summary>
    /// <remarks>
    /// У пула, собранного без пресета, — все известные имена: такие пулы встречаются
    /// только в тестах операторов.
    /// </remarks>
    public IReadOnlyList<string> KnownBlobs { get; init; } = KnownBlobsDefault;

    /// <summary>Что шаблон может исполнить; <c>null</c> — пул без пресета, проверка выключена.</summary>
    public GenePoolCapabilities? Capabilities { get; init; }

    /// <summary>Рецепты, отсеянные как неисполнимые для шаблона, — по имени приёма или образца.</summary>
    public IReadOnlyList<string> RejectedReasons { get; init; } = [];

    /// <summary>Допустимые значения <c>--out-range</c>.</summary>
    public IReadOnlyList<string> OutRanges { get; init; } =
        ["-d4", "-d6", "-d8", "-d10", "-d12", "-d14"];

    /// <summary>Допустимые значения <c>--payload</c>.</summary>
    public IReadOnlyList<string> KnownPayloads { get; init; } =
        ["tls_client_hello", "http_req", "tls_client_hello,http_req"];

    /// <summary>Оптимальные позиции разрезания для multisplit / multidisorder.</summary>
    public IReadOnlyList<string> SmartSplitPositions { get; init; } =
        [
            "1", "midsld", "host+2", "endhost-2", "sld+2", "sniext+1", "1,midsld", "1,host+2"
        ];

    /// <summary>Эффективные размеры перекрытия seqovl.</summary>
    public IReadOnlyList<int> SmartSeqOverlaps { get; init; } =
        [1, 568, 681, 1100, 1400];

    /// <summary>
    /// Рецепт исполним на шаблоне. У пула без шаблона — всегда: проверять не по чему.
    /// </summary>
    public bool IsRunnable(IReadOnlyList<string> steps) => Capabilities?.Runs(steps) ?? true;

    /// <summary>
    /// Блобы, рекомендованные для конкретного домена/сервиса, — только из объявленных шаблоном.
    /// </summary>
    /// <returns><c>null</c> — подходящего образца у шаблона нет, и шаг лучше не трогать.</returns>
    public string? GetRecommendedBlobForHost(string host, Random rng)
    {
        var lower = host.ToLowerInvariant();

        IEnumerable<string> Preferred() => lower switch
        {
            var h when h.Contains("youtube") || h.Contains("googlevideo") || h.Contains("google") =>
                ["tls_google", "tls_iana"],
            var h when h.Contains("discord") =>
                ["tls_sber", "tls_max", "tls_vk"],
            var h when h.Contains("steam") =>
                ["tls_steam_chat", "tls_steamstatic"],
            var h when h.Contains("twitch") =>
                ["tls_teamspeak", "tls_google"],
            var h when h.Contains("hetzner") || h.Contains("7tv") || h.Contains("cloudflare") =>
                ["tls_4pda", "tls_deepseek"],
            var h when h.Contains("vk") || h.Contains("mail.ru") || h.Contains("gosuslugi") =>
                ["tls_vk", "tls_gosuslugi"],
            _ => ["tls_google"]
        };

        var preferred = Preferred().Where(KnownBlobs.Contains).ToList();

        if (preferred.Count == 0)
        {
            // Своего образца для сервиса нет — берём любое объявленное приветствие TLS.
            preferred = KnownBlobs.Where(b => b.StartsWith("tls_", StringComparison.Ordinal)).ToList();
        }

        return preferred.Count == 0 ? null : preferred[rng.Next(preferred.Count)];
    }

    /// <summary>
    /// Очищает шаг от опций, ломающих TLS-рукопожатие на публичных CDN (например, tcp_md5).
    /// </summary>
    public static string SanitizeStep(string step)
    {
        return step.Replace(":tcp_md5", "", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Возвращает специализированный список проверенных рецептов для заданной секции сервиса,
    /// предотвращая деградацию рабочих секций в несовместимые стратегии.
    /// </summary>
    /// <remarks>
    /// Узкий список — только то, что шаблон исполнит; не исполнится ничего — общий пул.
    /// </remarks>
    public IReadOnlyList<IReadOnlyList<string>> GetRecipesForSection(string? sectionName)
    {
        if (string.IsNullOrWhiteSpace(sectionName))
            return KnownRecipeSteps;

        var lower = sectionName.ToLowerInvariant();

        if (lower.Contains("pass") || lower.Contains("исключен") || lower.Contains("netrogat"))
            return [["pass"]];

        IReadOnlyList<IReadOnlyList<string>>? narrow = null;

        if (lower.Contains("youtube") || lower.Contains("googlevideo") || lower.Contains("google"))
        {
            narrow =
            [
                ["multisplit:pos=sniext+1,midsld:seqovl=652"],
                ["multidisorder:pos=1,host+2,sld+2,sld+5,sniext+1,sniext+2,endhost-2:seqovl=1"],
                ["fake:blob=tls_max:badsum:repeats=4", "multidisorder:pos=1:seqovl=681:seqovl_pattern=tls_max"],
                ["fake:blob=tls_google:tcp_ts=-1000:repeats=2", "multisplit:pos=1:seqovl=568:seqovl_pattern=tls_google"],
                ["fake:blob=tls_iana:tcp_ts=-1000:badsum:repeats=3", "multisplit:pos=midsld:seqovl=1"],
                ["white_sandwich:blob=tls_google:before=4:after=2:badsum:pos=1,midsld"],
                ["syndata:blob=tls_google", "multisplit:pos=1:seqovl=568"]
            ];
        }
        else if (lower.Contains("discord"))
        {
            narrow =
            [
                ["fake:blob=tls_max:count=6:badsum:pos=1,midsld", "multidisorder:pos=1,host+2,sld+2:seqovl=1"],
                ["fake:blob=tls_sber:tcp_ts=-600000:repeats=4", "multisplit:pos=1:seqovl=681:seqovl_pattern=tls_sber"],
                ["fake:blob=tls_vk:tcp_ts=-1000:badsum:repeats=2", "multisplit:pos=midsld:seqovl=1"],
                ["multidisorder:pos=1,host+2,sld+2:seqovl=1"]
            ];
        }

        if (narrow is null)
            return KnownRecipeSteps;

        var runnable = narrow.Where(IsRunnable).ToList();
        return runnable.Count > 0 ? runnable : KnownRecipeSteps;
    }

    /// <summary>
    /// Собирает пул для шаблона: значения генов и рецепты, которые шаблон исполнит.
    /// </summary>
    /// <param name="preset">Шаблон, на котором собираются все особи.</param>
    /// <param name="providers">Приём → модуль Lua по разбору папки движка; <c>null</c> или пусто —
    /// движок не разобран, и кроме приёмов самого пресета ничего не добавляется.</param>
    public static GenePool ForPreset(ZapretPreset preset, IReadOnlyDictionary<string, string>? providers = null) =>
        ForPreset(preset, [preset], providers);

    /// <summary>
    /// Собирает пул для шаблона с донорами: рецепты доноров входят, только если шаблон их исполнит.
    /// </summary>
    public static GenePool ForPreset(
        ZapretPreset template,
        IReadOnlyList<ZapretPreset> donors,
        IReadOnlyDictionary<string, string>? providers = null) =>
        Build(GenePoolCapabilities.Of(template, providers), donors);

    /// <summary>
    /// Пул без шаблона: все рецепты каталога и связок, проверка исполнимости выключена.
    /// </summary>
    /// <remarks>
    /// Для тестов операторов и пустого списка пресетов; в эволюции такой пул не годится —
    /// он не знает, чего шаблон не потянет.
    /// </remarks>
    public static GenePool Unchecked() => Build(null, []);

    private static GenePool Build(GenePoolCapabilities? capabilities, IReadOnlyList<ZapretPreset> donors)
    {
        var recipes = new List<IReadOnlyList<string>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rejected = new List<string>();

        bool Offer(IEnumerable<string> rawSteps, bool sanitize)
        {
            var steps = (sanitize ? rawSteps.Select(SanitizeStep) : rawSteps).Select(s => s.Trim()).ToList();

            if (steps.Count == 0 || steps[0] == RecipeCatalog.Pass)
                return false;

            if (capabilities is not null && !capabilities.Runs(steps))
            {
                // Чем именно не выйдет: приём без модуля или образец без объявления.
                foreach (var step in steps)
                {
                    var missing = new List<string>();

                    if (!capabilities.Functions.Contains(GenePoolCapabilities.Head(step)))
                        missing.Add("приём " + GenePoolCapabilities.Head(step));

                    missing.AddRange(GenePoolCapabilities.BlobsOf(step)
                        .Where(b => !capabilities.Blobs.Contains(b))
                        .Select(b => "образец " + b));

                    rejected.AddRange(missing.Select(w => $"{w} — {steps[0]}"));
                }

                return false;
            }

            if (!seen.Add(string.Join('\n', steps)))
                return false;

            recipes.Add(steps);
            return true;
        }

        // 1. Рецепты самого шаблона и доноров — выверены авторами на живых сетях.
        foreach (var donor in donors)
        {
            foreach (var section in donor.ActiveSections)
                Offer(section.DesyncRecipes, sanitize: true);
        }

        // 2. Каталог рецептов.
        foreach (var catalogRecipe in RecipeCatalog.All)
            Offer(catalogRecipe.Steps, sanitize: true);

        // 3. Синергетические связки (DPI Bypass Synergy Chains).
        string[][] advancedSynergies =
        [
            // YouTube / Google / Googlevideo
            ["multisplit:pos=sniext+1,midsld:seqovl=652"],
            ["multidisorder:pos=1,host+2,sld+2,sld+5,sniext+1,sniext+2,endhost-2:seqovl=1"],
            ["fake:blob=tls_max:badsum:repeats=4", "multidisorder:pos=1:seqovl=681:seqovl_pattern=tls_max"],
            ["fake:blob=tls_google:tcp_ts=-1000:repeats=2", "multisplit:pos=1:seqovl=568:seqovl_pattern=tls_google"],
            ["fake:blob=tls_iana:tcp_ts=-1000:badsum:repeats=3", "multisplit:pos=midsld:seqovl=1"],
            ["white_sandwich:blob=tls_google:before=4:after=2:badsum:pos=1,midsld"],
            ["syndata:blob=tls_google", "multisplit:pos=1:seqovl=568"],
            // Discord: Fake + Multidisorder с badsum / seqovl
            ["fake:blob=tls_max:count=6:badsum:pos=1,midsld", "multidisorder:pos=1,host+2,sld+2:seqovl=1"],
            ["fake:blob=tls_sber:tcp_ts=-600000:repeats=4", "multisplit:pos=1:seqovl=681:seqovl_pattern=tls_sber"],
            ["fake:blob=tls_vk:tcp_ts=-1000:badsum:repeats=2", "multisplit:pos=midsld:seqovl=1"],
            // Cloudflare / Hetzner / 7tv: 4pda / DeepSeek
            ["fake:blob=tls_4pda:tcp_ts=-600000:repeats=4", "multisplit:pos=1:seqovl=568:seqovl_pattern=tls_4pda"],
            ["fake:blob=tls_deepseek:tcp_ts=-1000:repeats=2", "multisplit:pos=1:seqovl=1"],
            // Steam / Twitch: Steam Chat & Teamspeak
            ["fake:blob=tls_steam_chat:tcp_ts=-1000:repeats=2", "multisplit:pos=1:seqovl=1"],
            ["fake:blob=tls_teamspeak:tcp_ts=-1000:repeats=2", "multisplit:pos=midsld:seqovl=1"],
            // Мультидоменное расщепление хоста
            ["hostfakesplit_multi:hosts=google.com,vimeo.com:tcp_ts=-1000:repeats=2"]
        ];

        foreach (var syn in advancedSynergies)
            Offer(syn, sanitize: false);

        // Образцы для мутаций — только объявленные шаблоном; порядок устойчив.
        IReadOnlyList<string> blobs = capabilities is null
            ? KnownBlobsDefault
            : capabilities.Blobs
                .OrderBy(b => b.StartsWith("tls_", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(b => b, StringComparer.Ordinal)
                .ToList();

        return new GenePool
        {
            KnownRecipeSteps = recipes,
            KnownBlobs = blobs,
            Capabilities = capabilities,
            RejectedReasons = rejected.Distinct().ToList()
        };
    }

    /// <summary>Все имена образцов, встречающиеся в поставляемых пресетах.</summary>
    private static readonly string[] KnownBlobsDefault =
    [
        "tls_google", "tls_vk", "tls_4pda", "tls_sber", "tls_vk_kyber",
        "tls_deepseek", "tls_iana", "tls_max", "tls_teamspeak", "tls_steam_chat",
        "tls_steamstatic", "tls_awswaf", "tls_gosuslugi",
        "tls1", "tls2", "tls3", "tls4", "tls5", "tls6", "tls7",
        "tls8", "tls9", "tls10", "tls11", "tls12", "tls13", "tls14",
        "tls17", "tls18"
    ];

    /// <summary>
    /// Собирает пул по пресетам: первый — шаблон, остальные — доноры.
    /// </summary>
    public static GenePool FromPresets(IReadOnlyList<ZapretPreset> presets) =>
        presets.Count == 0
            ? Unchecked()
            : ForPreset(presets[0], presets, providers: null);
}
