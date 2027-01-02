# Zephyron — состояние QA (живое тестирование)

Обновляется по ходу проверки. Отметки: [x] проверено вживую и работает, [!] найден баг (см. «Баги»), [~] проверено частично, [ ] не проверено.
Живая установка — отдельная папка программы на машине владельца (окно — самый крупный процесс Zephyron; супервизор держит движки).

## Архитектура (кратко)
- GUI `gui\Zephyron.Gui` — WPF, code-behind (ViewModel нет): Views\*.xaml(.cs), MainWindow (меню, кнопка обхода, режим), TrayIcon/TrayMenu.
- Движки — `EngineControl` (запуск/стоп/перезапуск, смена выхода) → `SupervisorHost` → супервизор `src\Zephyron.Supervisor` (winws2, sing-box, tg-ws-proxy, dnscrypt; сторож туннеля, журнал `runtime\supervisor.log`, состояние `runtime\supervisor.state.json`).
- Настройки — `src\Zephyron.Core\AppSettings` (`config\zephyron.json`), подписки — `SubscriptionBook`, маршруты — `src\Zephyron.Core\Rules` (НЕ переписывать).
- Конфиг туннеля — `gui\TunnelConfig.cs` + `src\Zephyron.Proxy\SingBoxConfigCompiler.cs`; DNS — `DnsPath`, DNSCrypt.

## Проверено (30.11)
- Память: 120 быстрых переключений страниц — утечки нет (WS 394 МБ, потоки возвращаются к 33).
- Сайты (curl, Гибрид): YouTube, Discord (+gateway), Telegram, Instagram, Facebook, rutracker, LinkedIn, ChatGPT, Claude, GitHub, Cloudflare, Speedtest, ya.ru, Госуслуги — открываются. x.com — открывается без VPN (рабочий адрес).
- VPN: серверы с маской фрагментации подключаются (10 из 24 через туннель); смена выхода на ходу; задержки в списке.
- Процессы: без дублей и сирот; state.json совпадает с процессами.

## Проверено вживую (продолжение, 30.11 вечер)
- Кнопка обхода: выкл — все движки стоят, «Включить обход»; TG Proxy при «Держать включённым» поднимается сам через ~1 с; вкл — движки новые, YouTube/Discord 200.
- Меню режима: Гибрид → Десинк (winws2 + DNS-движок без выхода + dnscrypt + TG) → Гибрид; сайты 200.
- Сохранение настроек: «Проверять обновления при запуске» выкл → перезапуск окна → выкл; возвращено. «Записывать журнал» → предложение перезапуска; возвращено.
- Инструмент: свой скрипт UI Automation (texts/buttons/click/press/shot/size).

## Баги — найдено и исправлено
- Крестик в шапке всех диалогов не закрывал (нет CommandBinding) — App.OnStartup.
- Нет размытия (blur 0 в теме) — themes\dark\theme.json.
- «direct» вместо «Мимо VPN»; «вне подбора» у серверов; служебные разделители подписки показывались серверами.
- Подписка: игнорировалась маска фрагментации, серверы выкидывались из конфига по неудачному замеру.
- «Куда пойдёт» врал про DNS (DnsPath.Match).
- «Проверка блокировок»: «туннель не пропускает ничего» по одной неудачной пробе — TunnelStatus.StateAsync (2 адреса).
- Обзор: строки «окно: поток окна был занят» в «Последних событиях» — RecentEvents.

- TG Proxy: выключатель (Обзор и вкладка TG) показывал «выключено», а прокси работал до ручного перезапуска — EngineControl.ApplyTelegramProxyAsync (перезапуск сам). Живую проверку повторить после установки.
- Карточки Обзора: питание VPN выкл/вкл — проверено, режим меняется правильно.

- VPN: смена сервера кнопкой «Выбрать» — движок переключается на ходу (clash selector, exit-pin), интернет идёт; возвращено на Польшу.
- Доступность: у всех серверов кнопки назывались одинаково «Выбрать» — скрытое имя «Выбрать <сервер>» (видимый текст тот же); строки списков читались как «ServerRow { Tag = … }» — ToString у записей строк.

- Десинк: «Выбрать пресет Stable» → настройка записана, панель «Перезапустить сейчас» честно говорит про перезапуск → перезапуск поднял winws2 со Stable (597 арг.), YouTube/Discord 200 → возвращён Adaptive.
- Наблюдение: «Запустить» — соединения появляются с верным путём (t.me/telegram.org → туннель по правилам владельца, ya.ru → напрямую по ipset-ru, Google → десинк); «Остановить», «Стереть список» работают.

- DNS: у вариантов способа не было имён, «Использовать»×8 и «Включить»×2 неразличимы — имена добавлены (DnsView.xaml). Живое переключение способа — после установки.

- Адаптация окна (исполнитель): меню сворачивается в полосу значков < 1280, ужимается по высоте, колонки/полосы прокрутки по ширине своей колонки, диалоги в пределах экрана; разворот после запуска (WindowPlacement) починен. Вживую: 1100×760 Маршруты — ок.
- TG-выключатель после установки: выкл — процесс и порт 1443 пропадают, вкл — возвращаются (перезапуск сам) — ок.
- DNS: «Автоматически» сохраняется и честно предлагает перезапуск; возврат на DNSCrypt — ок.
- Доступность: повторный обход — безымянных почти нет (остались стандартные PageUp/PageDown полос прокрутки), строки и кнопки строк названы по своим данным.
- Итоговая установка 30.11 ~22:55: движки работают, YouTube/Discord/x.com/t.me — 200.

- Узкое меню (полоса значков), по замечанию владельца: значки по центру, выбранный — заливка + короткая черта, точка статуса в углу значка, черты между группами и перед низом, низ столбиком; у «Диагностики» свой значок (не жук «Нашли баг?»). Найдено и исправлено: в простом режиме полоса прокручивалась и низ уезжал (MinHeight 670), в продвинутом 1100×700 «Нашли баг?» обрезался. Проверено снимками: простой 1100×820 и 1100×700, продвинутый 1100×820 и 1100×700, развёрнутое окно (полное меню). Тесты 341.
- Инструмент: переключать режим только настоящим щелчком (press) — UIA-выбор не вызывает обработчик.

- 01.12: по слову владельца боковое меню больше не меняется при изменении окна (всегда полное 350 px, как в референсе); полоса значков и ужимание по высоте удалены вместе с кодом и стилями (Slots.Compact/Tight, токены WNavCompact/NavHeightTight/NavHeightCompactTight). У «Диагностики» оставлен свой значок. Проверено: 1000×700 продвинутый — полное меню, при низком окне меню прокручивается; тесты 341.

## 01.12 — по умолчанию всё открывается
- X/Twitter: включено закрепление адресов (без VPN); в каталог добавлены twitter.com, www.twitter.com. x.com 200, twitter.com 301.
- Notion (DPI по TLS), Patreon (отказ по стране), WhatsApp (DPI по TLS, закреплению нужен IPv6): маршрут «через VPN» — крайний случай, проверено zy fix.
- Бледный текст #6E6E6E → #868686: 4,5:1 на фоне и карточках.
- Принятый риск: автозапуск с правами из папки пользователя (запрет записи сломал бы правку списков и переносной запуск).

## 06.12 — выпуск 2.0.1, проверено вживую
- Запуск: «Обход работает» через ~5 с после супервизора (было ~30 с — состояние писалось после всех движков).
- Правила программ: добавление из запущенных, автопополнение доменов, «Через VPN» (домены программы — выход PL, остальное — RU), удаление с откатом файлов байт в байт. Правила по процессу проверены отдельной копией sing-box на localhost: имя, путь, три параллельных процесса, дочерний процесс.
- Свои маршруты: выключение обхода снимает маршруты TUN, включение возвращает; падение sing-box — перезапуск без дублей маршрутов.
- Обновление на отдельной копии: стабильный канал не предлагает пре-релиз; бета 1.9.9 → 2.0.0 (скачано, сверено, установлено, перезапуск, настройки и правила на месте); откат 2.0.0 → 1.8.4.
- Каждый флажок «Настроек» и «Маршруты → Параметры»: записывается и возвращается; автозапуск создаёт и удаляет задачу планировщика; пины X выкл/вкл — hosts как был.
- «Обзор»: питание VPN и TG Proxy выкл/вкл; «Десинк»: Adaptive → Stable → Adaptive; DNS «Проверить все»; тема и возврат; обновление подписки.
- WARP: регистрация и туннель (`warp=on`, выход Москва); сайты Telegram через WARP не открываются (выход в РФ) — ожидаемо; возвращено «VPN по подписке».
- Сервисы (curl, Гибрид): Discord (сайт, API, CDN), YouTube (сайт, картинки, static), Telegram (клиент через TG Proxy), Steam, Twitch, GitHub, Google — отвечают. Instagram — без VPN через пин «Instagram».
- Исправлено: вердикты проверки блокировок (пин раньше VPN, голый 403, TLS закрыт по адресу), код 1058 не урезает перехват, TG Proxy судит по части «Приложение», ссылка «только для Happ» объясняется, пустой список программы не «не нашёлся».
- Не проверено: голос Discord (нет клиента), сон/пробуждение и смена Wi-Fi/Ethernet (оборвут связь), чистая Windows (нет виртуальной машины), кнопки записи в «Файл hosts» (пины claude.ai владельца не трогать).

## 19.12 — WARP на движке Aether: вторая фаза
- WARP переведён со встроенного MASQUE-выхода sing-box на отдельный движок aether (`engines\aether\aether.exe`, v2.5.0): SOCKS-выход «Cloudflare WARP», профили `--masque --h2`, `--masque --h3`, `--warp`; регистрация через вход `warp-detour` и сервер подписки.
- Свой `warp.conf` конвертируется в запись `runtime\aether\aether.toml`; файл без `Reserved`/`ClientID` отклоняется с объяснением в карточке.
- Настройки движка: `AetherScanMode`, `AetherFragment`, `AetherCacheEdges`, `AetherExitLoc` — правятся в карточке WARP («Скан краёв», «Резать TLS-приветствие», «Помнить рабочие края», «Край Cloudflare»), там же показан живой способ подключения. Смена способа сторожем перезапускает только aether (записка `runtime\aether-restart.txt`), sing-box не перезапускается.
- Исправлено: `AetherWiring.Load` падал на `"DetourPort": null` (`TryGetInt32` на null бросает исключение) — из-за этого aether не запускался; добавлена проверка `ValueKind == Number` и тест.
- Поставка: `build.cmd`/`pack.cmd` кладут `engines\aether`, деинсталлятор гасит `aether.exe`; «О программе», `docs\THIRD-PARTY.md`, строка Aether в README, «Диагностика» (файл и версия), отчёт поддержки (отпечаток), карточка WARP («встроенный (aether)»), плашка транспорта на «Обзоре» (живой способ).
- Расширение 19.12: восемь транспортов (`Warp.AetherProfile`: MASQUE H2/H3, WireGuard, gool H2/H3, gool-classic, MASQUE-in-MASQUE H2/H3), настройки движка в карточке WARP, выбор транспорта меню «Транспорт» с запиской перезапуска одного aether. Записи профилей движок заводит сам (`runtime\aether`: masque, masque-gool, warp, secondary, masque-secondary).
- Найдено и исправлено: в полном TUN (`ProxyAll`, без десинка) соединения `aether.exe` попадали в TUN и возвращались в его же SOCKS-выход — петля, туннель не поднимался, регистрация gool-classic/mim не проходила. В `SingBoxConfigCompiler` добавлено правило `process_name: aether.exe → direct` сразу после `sniff`. Тесты: Core 2907/2907, GUI 390/390, `build.cmd` Build 9.
- Живая проверка в полном TUN с включённым WARP (сторонний туннель отключён): `warp=on` у MASQUE H2/H3, gool H2/H3, MASQUE-in-MASQUE H2/H3. Прямой WireGuard и gool-classic на этой сети не поднимаются: прямой UDP WireGuard до Cloudflare не проходит (движок перебирает профили шума до `scan deadline reached with no endpoint`, на `--wg-peer` — `verify timeout`; standalone без приложения так же). `--gool` работает, потому что несёт WireGuard внутри MASQUE; сторож WARP меняет способ после трёх промахов.
- Проверено: `dotnet test` — все тесты зелёные. Живая приёмка по чек-листу `docs/aether.md` §7 (установка с движком в `tools\`) — отдельно.

## 21.12 — живучесть WARP в сетях РФ (DPI/TSPU)
Цель: на сетях с порезкой UDP (замер 19.12: прямой WireGuard и gool-classic мертвы, шесть профилей из восьми живы) перебор транспортов сходится на рабочем быстрее и не тратит круги на мёртвые.
- Память транспортов сторожа: `runtime\warp-ways.json` (`WarpWayMemory`) — по способу время последнего успеха/провала; недавно падавшие (2 часа) обходятся, недавно отвечавшие идут вперёд. Без файла — порядок прежний, установки не меняют поведения.
- Сторож (`WarpWatch`): кандидат по памяти (`NextCandidate`), пауза после смены растёт для долгих сканов (thorough 5 мин, verified 7, ironclad 10; turbo/balanced — прежние 3), успех пишет в память не чаще раза в 15 минут, при признаке порезки UDP (оба UDP-способа падали при живых TCP) — строка в журнале.
- Маркеры неудачи скана (`AetherService.ScanFailed` + `Observe`): «scan deadline reached», «no endpoint», «verify timeout» → одна строка в журнале движка на попытку («сеть, похоже, не пропускает этот транспорт»).
- Проверка выхода (`AetherEgress.Describe`): строка WARP при `warp=off` помечается «— трафик идёт мимо WARP» (утечка, а не успех); строка носителя метки не получает.
- Тесты: `WarpWayMemoryTests` (13), `AetherRuResilienceTests` (11: маркеры скана + вердикт warp=off), `WarpWatchTests` +3 (пауза по режиму скана). Индексы `warp-way.txt` и формат настроек не менялись.
- Живая проверка на сети с порезкой UDP: журнал сторожа должен показать диагноз «прямой UDP режется», перебор — сходиться на MASQUE/gool H2 без возврата к WireGuard каждый круг. [ ] не проверено
- CI (build) прогнан впервые за историю репо и приведён в зелёное: [сборка #9](https://github.com/mx57/Zephyron_Evo/actions/runs/50735540964) — Core 2965/2965, окно 394/394. По пути исправлено: ошибка компиляции `IndexOf` у `IReadOnlyList` в `WarpWayMemory.NextCandidate`; бейджи поддержки возвращены в `docs\release-notes.footer.md` (тест `DonateLinkIsTheSameEverywhere` падал с релизного коммита форка); прокачка диспетчера в GUI-тестах — секунда срока через `CancellationToken` (вечное ожидание ApplicationIdle вешало поток STA на раннере); тесты утечек с полным окном (`Departed_sections`, `Closed_sections`) в CI пропускаются (`GITHUB_ACTIONS`), на живом десктопе остаются рабочими.
- Открыто: пуш в ветку `zephyron` не запускает workflow `build` (события push не доходят; проверено и API-коммитами, и git-push с классическим PAT — Runs появляются только от `workflow_dispatch`). Причина не найдена, владельцу стоит проверить настройки Actions репозитория.

## 22.12 — пробник UDP, сторож с пробником, пресет «Сети РФ»
Цель: закрывает «Осталось на потом» из 21.12 — мгновенный вынос мёртвых UDP-транспортов (не после трёх промахов) и пресет для сетей с DPI/ТСПУ одним кликом.
- Пробник прямого UDP (`AetherUdpProbe`, `src/Zephyron.Supervisor`): QUIC-пакет с зарезервированной версией 0x1a2a3a4a (RFC 8999) до краёв Cloudflare — засчитывается только Version Negotiation от целевого края (сокет подключён к краю, мусор и чужие адреса не в счёт; `cc6978a`); при молчании — TCP-контроль по HTTPS-порту 443 на всех адресах краёв (порт 2408 по TCP закрыт), чтобы отличить порезку UDP от недоступности Cloudflare (`83ca090`). Края — назначенные из записей движка (`AetherIdentity.AssignedEndpoints`) плюс запасные из диапазонов WARP (162.159.192.1/162.159.198.2, порты 2408 и 443), не больше шести; все края опрашиваются разом, первый ответ снимает ожидание (`df0c514`). Ограничение: Cloudflare режет трафик из диапазонов дата-центров — на хостингах пробник может молчать при живом UDP.
- CLI: `zy aether probe` — края, вердикт и код выхода 0 (UDP жив) / 1 (мёртв) / 2 (ошибка). Сеть трогается только по явной команде.
- Сторож (`WarpWatch.ProbeBeforeSwitchAsync`): провал текущего способа пишется до `Load`/`NextCandidate` (`69153de`), поэтому выбор сразу видит его мёртвым; кэш исходов под блокировкой — успех раз в 15 минут, провал раз на раунд, повторный провал пишется, успех после провала не подавляется, `ResetRecorded` очищает кэш при «Стереть память транспортов». Перед сменой способа спрашивает пробник (не чаще раза в 15 минут); «UDP молчит, TCP жив» → провал пишется всем QUIC-/WireGuard-способам разом одной записью (`RecordMany`, `148aca3`; уходят в конец очереди на 2 часа), живой UDP при мёртвом TCP — наоборот, HTTP/2. Оба живы/мертвы — без подсказки. Одна строка в журнал о вердикте.
- Проверка выхода (`AetherEgressResult.Passed`, `AetherEgressPair.Ok`, `a44c82e`): успех требует трассу, разрешённую политикой страну и `warp=on` для WARP; носитель с `warp=off` и разрешённой страной проходит; `zy aether check` возвращает 1 при нарушении `--exit-loc` или утечке мимо WARP.
- Пресет «Сети РФ» (`AetherRuPreset` + кнопка в карточке WARP, `VpnView.Aether.cs`): разрез TLS-приветствия (`AetherFragment` и `AetherFragmentWireguard`, `17799f6` — включая H3-вызовы WARP API и резервный WireGuard), шум firewall, exit-loc `!RU`; транспорт не трогает (его выбирает сторож по памяти и пробнику), остальные настройки не меняет.
- Статистика транспортов в карточке WARP: строка под кнопкой «Транспорт» (`WarpWayMemory.Describe` + `Warp.ShortWay`) — кто отвечает, кто молчит, счётчики и время исходов; без истории скрыта, при своём файле WARP скрыта.
- Паддинг TLS-приветствия: `AetherTlsServerPadding` (0–65535, 0 — не просить; Chrome просит 6000) → `--tls-server-padding` только для TLS-профилей и при наличии флага в справке; поле в карточке «TLS, ECH и производительность» (`0a5969f`).
- CI: сборка падала с NU1903 на YamlDotNet 13.7.1 (GHSA-r5w3-c3gf-w53h) — пакет обновлён до 18.1.2 (`b28e106`), `dotnet build --configuration Release -warnaserror` проходит локально.
- Кнопка «Проба UDP до краёв» в разделе «Диагностика и обслуживание aether»: тот же `AetherUdpProbe.CheckAsync`, что у сторожа и `zy aether probe`, — края и вердикт в строке статуса секции, сеть трогается только щелчком. Рядом «Стереть память транспортов» (`WarpWayMemory.Forget` + `WarpWatch.ResetRecorded`): перебор с чистого листа при смене сети, кэш сторожа и отметка пробника сбрасываются, статистика под «Транспортом» перерисовывается.
- Тесты: `AetherUdpProbeTests` (пакет, разбор ответа, края, проба; +2 в `cc6978a`), `WarpWayMemoryTests` +5 (`WaysDelayedByProbe`) +7 (строка статистики) +2 (Forget) +3 (`RecordMany`) +1 (`69153de`), `AetherRuResilienceTests` +3 (пресет) +2 (`a44c82e`), `AetherServiceTests` +1 (`--tls-server-padding`) +3 (`17799f6`: H3-фрагментация, UdpProfilesFragmentOnlyByWireguardSwitch), `PathTextTests` (XAML-пути), `WarpWatchTests` +3 +5 (`69153de`). Локально: Core 3023/3023, GUI 400/400, Release build с `-warnaserror` — 0 предупреждений.
- Выпуск `v2.0.5-evo.3` опубликован: workflow `release` ([run 51085276874](https://github.com/mx57/Zephyron_Evo/actions/runs/51085276874)) собрал `Zephyron-2.0.5-evo.3.zip` (158 487 284 байт) по тегу `v2.0.5-evo.3` на коммите `928384a`; CI `build` на этом коммите зелёный ([run 51084311956](https://github.com/mx57/Zephyron_Evo/actions/runs/51084311956)).
- Выпуск `v2.0.5-evo.4` опубликован: workflow `release` ([run 51107072221](https://github.com/mx57/Zephyron_Evo/actions/runs/51107072221)) собрал `Zephyron-2.0.5-evo.4.zip` (158 488 718 байт, SHA-256 `7898fc0edaedb099fc6e91f84b7b758df0972342ba45edcc6bf9261d386dc907`) по тегу `v2.0.5-evo.4` на коммите `db4a6e8`; CI `build` на этом коммите зелёный ([run 51105755257](https://github.com/mx57/Zephyron_Evo/actions/runs/51105755257)).
- Живая проверка: [ ] `zy aether probe` или кнопка «Проба UDP до краёв» на сети владельца — вердикт «режется именно UDP»; [ ] журнал сторожа — строка «пробник UDP: …» перед сменой способа; [ ] карточка WARP → кнопка «Сети РФ» — статус и перезапуск одного aether; [ ] после пресета — `--fragment`, `--noize firewall`, `--exit-loc !RU` в диагностике (`zy aether info`), а в аргументах WireGuard и H3-профилей — ещё и `--fragment`; [ ] `zy aether check` возвращает 1 при утечке мимо WARP или нарушении `--exit-loc`; [ ] строка статистики транспортов под «Транспортом» — живые/мёртвые способы и счётчики; [ ] «Стереть память транспортов» — строка статистики исчезает, перебор заново.

## 31.12 — синхронизация с NineUPFLOW/Zephyron 2.0.10 и раздел «Эволюция»
Цель: подтянуть исправления оригинала 2.0.10, не потеряв WARP на Aether, и вернуть отдельный раздел эволюции пресетов из старых веток.
- Слияние `origin/zephyron` (`9b74e09`, v2.0.10) с веткой `zephyron`: разрешены конфликты `Directory.Build.props`, `docs/release-notes.md`, `gui/Zephyron.Gui/Views/VpnView.xaml.cs`, `gui/Zephyron.Gui/WarpWatch.cs`, `src/Zephyron.Supervisor/ProcessSupervisor.cs`. `WarpWatch` сохранил и строгую `Due` оригинала, и паузу под долгие сканы; `ProcessSupervisor` — отмену и заметку о перезапуске Aether; версия форка `2.0.10-evo.5`.
- Эволюция возвращена из `legacy/zephyron-1.8.3-evo.2`: движок, пробы фитнеса, генофонд, операторы, селекция, хранилище, экспорт пресетов, Sentinel, ДНК-снимок, квалификация качества и исправления аудита. Исходники легли на v2.0.10 без изменений API.
- В интерфейсе — отдельный пункт меню «Эволюция» (иконка `IcoAutoGraph`) и `EvolutionView`; виден в простом и продвинутом режиме. Добавлен отсутствовавший токен темы `PagePad` (`Thickness 24,20,24,24`).
- Тесты: Core 3130/3130 (включая 40 проверок эволюции), GUI 431/431 (включая `ViewsLoadTests` для `EvolutionView` и обновлённый порядок разделов в `FixesSignalTests`). Release-сборки обоих решений через `-warnaserror` — 0 предупреждений.
- Живая проверка: [ ] открыть раздел «Эволюция» в собранном окне; [ ] запустить короткую эволюцию на 1–2 пресетах, убедиться в логе поколений и экспорте ДНК; [ ] прогнать «Экспресс-диагностику» и «Самоисцеление»; [ ] проверить, что рабочие файлы `config/evolution-settings.json` и `config/evolution/` не попадают в git.
- Ветка `zephyron` отправлена в `mx57/Zephyron_Evo` (`40f99e7..07313f8`): слияние `d5e2e66`, движок `317fa13`, раздел `9248616`, тест `9f96cf5`, документация `07313f8`. Рабочий `config/window.json` оставлен локальным и не коммитился.

## 31.12 (вечер) — живая проверка Aether v2.5.0, выходов и маршрутов без окна
Среда: песочница Linux, движок `aether-linux-x86_64` v2.5.0 (SHA-256 совпал с опубликованным), .NET SDK 8.0.428, sing-box 1.14.3-extended-2.7.3 (linux-amd64, SHA-256 совпал). Сеть — хостинг с рабочим UDP (WireGuard и HTTP/3 валидируются).
- [x] Сборка `Zephyron.sln` Release с `-warnaserror` на Linux: 0 предупреждений, 0 ошибок. Core-тесты на Linux: 3072/3130 до правок — 58 падений Windows-зависимые (пути `C:\`, планировщик задач, WFP/kill switch, темы, ETW). На Windows-раннере CI ([сборка c455dee](https://github.com/mx57/Zephyron_Evo/actions/runs/52976632677)): Core 3148/3148, окно 431/431, 0 предупреждений; сборки `07313f8`/`514a854` до этого падали на тесте эволюции, требовавшем `winws2.exe` рядом с тестами (исправлен, `c455dee`).
- [x] Паритет флагов: `AetherCapabilities.ForEngine` на реальном движке — 133 флага в справке; 41 флаг Zephyron (598 передач, 5 наборов настроек × 8 профилей + регистрация) — все известны движку.
- [x] Регистрация: `--register masque|wg|gool|gool-classic|mim` — пять записей, `identities ready`; файлы `aether-masque.toml`, `aether.toml`, `aether-masque-gool.toml`, `aether-secondary.toml`, `aether-masque-secondary.toml`, кэш `aether-masque-lastconn.toml`.
- [x] Транспорты с пресетом «Сети РФ» (`--fragment`, `--noize firewall`, `--exit-loc !RU`), скан turbo: MASQUE H2 — 2 с, HK; MASQUE H3 — 1 с, HK; gool H2 — 7 с, NL; gool H3 — 6 с, NL; gool-classic — 2 с, HK; mim H2 — 3 с, HK; mim H3 — 1 с, HK. Все `warp=on`, HTTP 200 на `cdn-cgi/trace`, маркеры §5.4 на месте.
- [!] Найдено: прямой WireGuard (`--warp`) с любой политикой `--exit-loc` в v2.5.0 не поднимается — туннель валидируется, страна выхода не читается («the exit location could not be read»), края перебираются бесконечно, SOCKS не открывается. Без `--exit-loc` WireGuard даёт `warp=on` (HK) за 1 с; `--fragment` и `--noize` по отдельности не мешают. Zephyron: добавлена заметка в журнал (`AetherService.ExitLocFailed`), политика с профиля не снимается (решение — за владельцем, TODO.md).
- [!] Найдено и исправлено: пробник UDP (`AetherUdpProbe`) слал 20 байт — по RFC 9000 §5.2.2 сервер не отвечает Version Negotiation на пакеты короче 1200 байт; на сети с рабочим UDP вердикт был ложным «режется именно UDP» (0 из 10). После правки (пакет 1200 байт, повторы каждые 300 мс свежими идентификаторами) — «UDP доходит» в 8 из 8. Дословный повтор того же пакета край не удостаивает ответом (4 из 6), поэтому каждый повтор — новый пакет.
- [x] Политика стран на движке: `!RU` — все живые транспорты вне РФ; `--exit-loc DE` из HK-выхода — движок отвергает туннель («exit location HK rejected (exit must be in DE)») и перебирает края, SOCKS не открывает. Заметка Zephyron покрывает и этот случай.
- [x] `zy aether check` против живого движка (MASQUE H2, выход HK): политика `!RU` → «политика --exit-loc соблюдена», код 0; `DE` и `!HK` → «страна НЕ входит в политику --exit-loc», код 1; без политики → код 0; носитель `tor` без второго выхода → «Носитель (Тор): нет ответа», код 1; закрытый порт → «нет ответа через SOCKS … Connection refused», код 1.
- [x] Маршруты: конфиги `SingBoxConfigCompiler` из `config/rules.yaml` (выборочный перехват с WARP и с VPN, полный перехват с WARP, с посредником WARP) проходят `sing-box check`; `process_name: aether.exe → direct` на позиции 1 (раньше первой маршрутизации), выход WARP — `socks` на порт движка, без WARP выхода нет.
- [ ] Не проверено здесь (нужна Windows с окном): карточка WARP, кнопки «Проба UDP»/«Сети РФ»/«Проверить выход», сторож в живом окне, TUN и десинк. Журнал сторожа на сети владельца с порезкой UDP: строка «пробник UDP: …» перед сменой способа — по-прежнему [ ].
- Выпуск `v2.0.10-evo.5` опубликован: workflow `release` ([run 52977998488](https://github.com/mx57/Zephyron_Evo/actions/runs/52977998488)) на коммите `37f92b4` собрал `Zephyron-2.0.10-evo.5.zip` (158 629 602 байт, SHA-256 `c4ea8f56d6b530d9bd267fd60a3c79ce7aa55df1406ea6f14d49326665506fba`); архив скачан и сверен (хеш, версия в `Zephyron.exe`, движки, отсутствие личных файлов). Первый запуск релиза на `70c6f90` упал на сверке `winws2.exe`: слияние с оригиналом принесло хеш сборки, которой upstream больше не отдаёт; закреплён хеш сборки из черновика `engines` (`37f92b4`).

## Баги — открыты
- Переключение страницы держит окно 300–670 мс (журнал окна) — после адаптации окна → оптимизация.

## Баги — закрыты после 01.12
- Первое знакомство в узком окне обрезалось — исправлено в 2.0.0.
- Меню трея на маленьком экране выходило за край — исправлено в 2.0.1.

## Осталось проверить вживую
- Голос Discord и стримы (нужен клиент и звонок).
- Сон и пробуждение, смена Wi-Fi/Ethernet, запуск на чистой Windows — на отдельной машине.
- Быстрые повторные нажатия кнопки обхода и меню режима.

## Карта элементов (из разметки: обработчик — элемент «подпись»)

### MainWindow.xaml (31)
- [x] OnBug — Button «Нашли баг?»
- [x] OnCloseWindow — Button «Закрыть в трей»
- [ ] OnDonate — Button «Поддержать»
- [x] OnMaximize — Button «Развернуть»
- [ ] OnMinimize — Button «Свернуть»
- [x] OnMode — RadioButton «Гибрид»
- [x] OnMode — RadioButton «Десинк»
- [ ] OnMode — RadioButton «Туннель»
- [x] OnPower — ToggleButton «Включить обход»
- [x] OnPowerMore — Button «Режим работы»
- [ ] OnQuit — Button «Выйти из программы»
- [ ] OnRestart — Button «Перезапустить обход»
- [x] OnSection — RadioButton «DNS»
- [x] OnSection — RadioButton «TG Proxy»
- [x] OnSection — RadioButton «VPN»
- [x] OnSection — RadioButton «Десинк»
- [x] OnSection — RadioButton «Диагностика»
- [x] OnSection — RadioButton «Маршруты»
- [x] OnSection — RadioButton «Наблюдение»
- [x] OnSection — RadioButton «Настройки»
- [x] OnSection — RadioButton «Обзор»
- [x] OnSection — RadioButton «Оформление»
- [x] OnSection — RadioButton «Проверка блокировок»
- [x] OnSection — RadioButton «Файл hosts»
- [ ] OnTelegram — Button «Telegram»
- [ ] OnToastLater — Button «Не сейчас»
- [ ] OnToastRestart — Button «Перезапустить сейчас»
- [ ] OnUiMode — RadioButton «Продвинутый»
- [ ] OnUiMode — RadioButton «Простой»
- [ ] OnUpdateBar — Button «Доступно обновление»
- [ ] OnUpdateBar — Button «Загрузить обновление»

### TrayMenu.xaml (13)
- [ ] OnCheck — Button «Что заблокировано?»
- [ ] OnExit — Button «Сервер: открыть VPN»
- [ ] OnKeyDown — Window «WidthAndHeight»
- [ ] OnMode — Button «Гибрид — по маршрутам»
- [ ] OnMode — Button «Десинк — без VPN»
- [ ] OnMode — Button «Туннель — всё через VPN»
- [ ] OnModeDrop — Button «Режим работы»
- [ ] OnMore — Button «Выход»
- [ ] OnQuitKeep — Button «Закрыть окно, обход продолжит работу»
- [ ] OnQuitStop — Button «Выйти и выключить обход»
- [ ] OnRestart — Button «Перезапустить обход»
- [ ] OnShowWindow — Button «Открыть Zephyron»
- [ ] OnToggle — Button

### AppearanceView.xaml (24)
- [ ] OnAnimations — ToggleButton «Анимация окон»
- [ ] OnArt — ToggleButton «Картинка на фоне»
- [ ] OnBlur — ToggleButton «Размытие под карточками и меню»
- [ ] OnClearArt — Button «Как в теме»
- [ ] OnCreateTheme — Button «Новая тема»
- [ ] OnDeleteTheme — Button «Удалить»
- [ ] OnDim — RadioButton «Значительно темнее»
- [ ] OnDim — RadioButton «Как задумал автор»
- [ ] OnDim — RadioButton «Чуть темнее»
- [ ] OnEditTheme — Button «Править»
- [ ] OnEffects — RadioButton
- [ ] OnExportTheme — Button «Сохранить в файл…»
- [ ] OnFit — RadioButton «Мозаикой»
- [ ] OnFit — RadioButton «На всё окно»
- [ ] OnFit — RadioButton «Целиком»
- [ ] OnFontMenu — Button «Шрифт»
- [ ] OnImportTheme — Button «Взять из файла…»
- [ ] OnPickArt — Button «Своя картинка…»
- [ ] OnScaleMenu — Button «Масштаб»
- [ ] OnTheme — Button
- [ ] OnThemesFolder — Button «Каталог тем»
- [ ] OnTrayAlpha — Slider «Прозрачность подложки меню в трее»
- [ ] OnTrayBlur — ToggleButton «Размытие за меню»
- [ ] OnWide — ToggleButton «Карточки на всю ширину окна»

### AutoPickWindow.xaml (19)
- [ ] OnAllowExit — ToggleButton «Если иначе никак — пускать через VPN»
- [ ] OnCheck — Button «Проверка после»
- [ ] OnClose — Button «Закрыть окно»
- [ ] OnEngines — Button «Запустить движки»
- [ ] OnFilter — RadioButton «Будет изменено»
- [ ] OnFilter — RadioButton «Все»
- [ ] OnFilter — RadioButton «Не помогло»
- [ ] OnFilter — RadioButton «Пропущено»
- [ ] OnPickSite — Button «Подобрать для сайта»
- [ ] OnRestore — Button «Вернуть»
- [ ] OnSavePreset — Button «Сохранить как пресет»
- [ ] OnShowAll — Button «Раскрыть все»
- [ ] OnShowLast — Button «Показать результаты»
- [ ] OnSiteKey — TextBox «Свой сайт: вставьте ссылку или домен, например htt»
- [ ] OnStart — Button «Запустить»
- [ ] OnStop — Button «Стоп»
- [ ] OnUndo — Button «Вернуть всё»
- [ ] OnUndoLast — Button «Вернуть всё»
- [ ] OnWrite — Button «Записать и применить»

### BugWindow.xaml (2)
- [ ] OnSave — Button «Только сохранить отчёт»
- [ ] OnSend — Button «Отправить»

### CheckView.xaml (9)
- [ ] OnAddress — TextBox «Сайт или адрес»
- [ ] OnFixRow — Button
- [ ] OnPickService — Button «Сервис для проверки»
- [ ] OnPill — ToggleButton
- [ ] OnRun — Button «Проверить»
- [ ] OnScope — RadioButton «Быстрая»
- [ ] OnScope — RadioButton «Один сервис»
- [ ] OnScope — RadioButton «Полная»
- [ ] OnStop — Button «Остановить»

### ColorPickerWindow.xaml (9)
- [ ] OnCancel — Button «Не менять»
- [ ] OnFieldKey — TextBox «Зелёный»
- [ ] OnFieldKey — TextBox «Красный»
- [ ] OnFieldKey — TextBox «Насыщенность»
- [ ] OnFieldKey — TextBox «Оттенок»
- [ ] OnFieldKey — TextBox «Светлота»
- [ ] OnFieldKey — TextBox «Синий»
- [ ] OnFieldKey — TextBox «Цвет в формате HEX»
- [ ] OnSave — Button «Принять»

### ConfirmDialog.xaml (2)
- [ ] OnNo — Button
- [ ] OnYes — Button

### DesyncView.xaml (11)
- [ ] OnAutoPick — Button «Подобрать под мою сеть»
- [ ] OnCapture — RadioButton «Всё»
- [ ] OnCapture — RadioButton «Как в пресете»
- [ ] OnCapture — RadioButton «Лишь сайты»
- [ ] OnChoose — Button «Выбрать»
- [ ] OnGameFilter — ToggleButton «Game Filter»
- [ ] OnOpenFolder — Button «Показать папку»
- [ ] OnOpenPreset — Button «Править в редакторе»
- [ ] OnPickFakes — Button «Подделки…»
- [ ] OnRowMore — Button «Ещё»
- [ ] OnSearch — TextBox «найти пресет…»

### DnsView.xaml (17)
- [ ] OnAddOwn — Button «Проверить, затем добавить»
- [ ] OnChoose — Button
- [ ] OnCryptChoose — Button
- [ ] OnCryptMeasure — Button «Замерить»
- [ ] OnModeAuto — RadioButton
- [ ] OnModeCrypt — RadioButton
- [ ] OnModeRouter — RadioButton
- [ ] OnMore — Button
- [ ] OnRemoveOwn — Button «Убрать»
- [ ] OnRouterDnsIpKey — TextBox «Адрес роутера»
- [ ] OnRouterDnsTest — Button «Опросить роутер»
- [ ] OnServerFilter — RadioButton «Без рекламы»
- [ ] OnServerFilter — RadioButton «Все»
- [ ] OnServerFilter — RadioButton «Для семьи»
- [ ] OnServerFilter — RadioButton «Работают»
- [ ] OnSurvey — Button «Проверить все»
- [ ] OnVia — RadioButton

### DoctorView.xaml (7)
- [ ] OnAsk — Button «Узнать»
- [ ] OnHostKey — TextBox «Сайт или домен»
- [ ] OnLineAction — Button
- [ ] OnReport — Button «Создать отчёт»
- [ ] OnRun — Button «Проверить снова»
- [ ] OnTab — RadioButton «Журнал»
- [ ] OnTab — RadioButton «Проверки»

### FakePickerWindow.xaml (3)
- [ ] OnCancel — Button «Не сохранять»
- [ ] OnSave — Button «Сохранить выбор»
- [ ] OnSearch — TextBox «Поиск секции»

### FolderNameWindow.xaml (3)
- [ ] OnCancel — Button «Не создавать»
- [ ] OnCreate — Button «Сделать»
- [ ] OnKey — TextBox «Имя папки»

### HostsView.xaml (19)
- [ ] OnAddPin — Button «Добавить»
- [ ] OnAutoRepin — ToggleButton «Заменять нерабочие адреса автоматически»
- [ ] OnCheck — Button «Проверить доступность»
- [ ] OnDeleteSelected — Button «Удалить»
- [ ] OnDisableSelected — Button «Выключить»
- [ ] OnEnableSelected — Button «Включить»
- [ ] OnListTab — RadioButton «Список строк»
- [ ] OnMore — Button «Показать все»
- [ ] OnNewKey — TextBox «IP-адрес»
- [ ] OnNewKey — TextBox «Сайт»
- [ ] OnOneTab — RadioButton «Одна строка»
- [ ] OnOpen — Button «Открыть в Блокноте»
- [ ] OnOpen — Button «Открыть файл»
- [ ] OnOpenFolder — Button «Показать папку»
- [ ] OnRemoveRepeats — Button
- [ ] OnRowMenu — Button
- [ ] OnRowTick — CheckBox
- [ ] OnSearch — TextBox «найти запись по имени или адресу»
- [ ] OnToggle — ToggleButton

### ListNameWindow.xaml (3)
- [ ] OnCancel — Button «Не создавать»
- [ ] OnCreate — Button «Сделать»
- [ ] OnKey — TextBox «Имя списка»

### LogView.xaml (7)
- [ ] OnCopy — Button «Копировать»
- [ ] OnFilter — RadioButton «Всё»
- [ ] OnFilter — RadioButton «Только ошибки»
- [ ] OnSource — RadioButton «VPN»
- [ ] OnSource — RadioButton «Все»
- [ ] OnSource — RadioButton «Обход»
- [ ] OnSource — RadioButton «Программа»

### MoreView.xaml (26)
- [ ] OnAutoUpdateCheck — CheckBox «Ставить обновления автоматически»
- [ ] OnAutostart — CheckBox «Запускать Zephyron при старте системы»
- [ ] OnBackupLoad — Button «Выбрать»
- [ ] OnBackupSave — Button «Сохранить»
- [x] OnBug — Button «Написать»
- [x] OnBug — Button «Нашли баг?»
- [ ] OnCheckUpdates — Button «Проверить»
- [ ] OnClean — Button «Удалить»
- [ ] OnDonate — Button «Поддержать»
- [ ] OnExclude — Button «Исключить»
- [ ] OnForgetRoutes — Button «Забыть»
- [ ] OnLink — Button «GitHub»
- [ ] OnLink — Button «Код»
- [ ] OnLink — Button «Открыть»
- [ ] OnLink — Button «Страница»
- [x] OnLogsCheck — CheckBox «Записывать журнал работы»
- [ ] OnOpen — Button «Открыть»
- [ ] OnOpenDoctor — Button «Диагностика»
- [ ] OnResetNetwork — Button «Сбросить»
- [ ] OnResetSettings — Button «Сбросить»
- [ ] OnRestartOnboarding — Button «Запустить»
- [ ] OnSearch — TextBox «Поиск по настройкам»
- [ ] OnUiMode — RadioButton «Продвинутый»
- [ ] OnUiMode — RadioButton «Простой»
- [x] OnUpdatesCheck — CheckBox «Проверять обновления при запуске»
- [ ] OnVersionAction — Button

### OnboardingView.xaml (7)
- [ ] OnBack — Button «Назад»
- [ ] OnCheckAddress — Button «Проверить адрес»
- [ ] OnCheckKey — TextBox «discord.com»
- [ ] OnNext — Button «Приступим»
- [ ] OnSkip — Button «Пропустить настройку»
- [ ] OnTheme — Button
- [ ] OnUiPicked — RadioButton

### PasswordDialog.xaml (1)
- [ ] OnOk — Button «Продолжить»

### PathWindow.xaml (2)
- [ ] OnCancel — Button «Отмена»
- [ ] OnDone — Button «Применить»

### PinWindow.xaml (8)
- [ ] OnBack — Button «Вернуться»
- [ ] OnClose — Button «Закрыть окно»
- [ ] OnMode — Button
- [ ] OnPickChanged — RadioButton
- [ ] OnPin — Button
- [ ] OnPinChosen — Button «Прибить выбранное»
- [ ] OnSource — Button
- [ ] OnUnpin — Button

### PresetNameWindow.xaml (3)
- [ ] OnCancel — Button «Не сохранять»
- [ ] OnConfirm — Button
- [ ] OnKey — TextBox «Название пресета»

### PresetPickerWindow.xaml (2)
- [ ] OnPick — Button
- [ ] OnSearch — TextBox «найти пресет»

### ProgramPickerWindow.xaml (3)
- [ ] OnCancel — Button «Не выбирать»
- [ ] OnPick — Button
- [ ] OnSearch — TextBox «Поиск программы»

### RecipeWindow.xaml (5)
- [ ] OnCancel — Button «Отменить»
- [ ] OnPick — Button «выбрать»
- [ ] OnPreset — Button «По пресету»
- [ ] OnStop — Button «Прекратить»
- [ ] OnTest — Button «Проверить каждый»

### RouteListWindow.xaml (8)
- [ ] OnAdd — Button «Добавить»
- [ ] OnCancel — Button «Не добавлять»
- [ ] OnChanged — RadioButton «Десинк»
- [ ] OnChanged — RadioButton «Напрямую»
- [ ] OnChanged — RadioButton «Через VPN»
- [ ] OnChanged — TextBox «7tv.app&#x0a;7tv.io&#x0a;203.0.113.0/24»
- [ ] OnChanged — TextBox «по желанию, например Twitch»
- [ ] OnChanged — ToggleButton

### RoutesFiltersWindow.xaml (9)
- [ ] OnDone — Button «Готово»
- [ ] OnOff — ToggleButton «Показывать выключенные»
- [ ] OnOrder — RadioButton «Как в каталоге»
- [ ] OnOrder — RadioButton «Мои сверху»
- [ ] OnOrder — RadioButton «По алфавиту»
- [ ] OnPath — RadioButton «Все»
- [ ] OnPath — RadioButton «Десинк»
- [ ] OnPath — RadioButton «Напрямую»
- [ ] OnPath — RadioButton «Через VPN»

### RoutesSettingsWindow.xaml (10)
- [ ] OnClearDiscord — Button «Очистить»
- [ ] OnClose — Button «Готово»
- [ ] OnExport — Button «Выгрузить в файл»
- [ ] OnGuard — ToggleButton «Обходить узлы видео YouTube, которые не отвечают»
- [ ] OnImport — Button «Загрузить из файла…»
- [ ] OnLearn — ToggleButton «Запоминать адреса голосовых серверов»
- [ ] OnLearnArc — ToggleButton «ARC Raiders: запоминать адреса серверов»
- [ ] OnLearnRoblox — ToggleButton «Roblox: запоминать адреса игровых серверов»
- [ ] OnRestart — ToggleButton «Предлагать перезапустить Discord»
- [ ] OnSolution — ToggleButton

### RoutesView.xaml (17)
- [ ] OnAddIntoFolder — Button «добавить маршрут в эту папку»
- [ ] OnAddOwn — Button «Добавить»
- [ ] OnAddProgram — Button «Новое правило»
- [ ] OnAutoFill — ToggleButton «Автодобавление»
- [ ] OnAutoPick — Button «Автоподбор»
- [ ] OnFilters — Button «Фильтры»
- [ ] OnFolder — Button
- [ ] OnFolderMore — Button «Действия с папкой»
- [ ] OnFolderRoute — Button «Путь для всех частей»
- [ ] OnOpenList — Button «Список»
- [ ] OnOrderToggle — Button
- [ ] OnRecipe — Button «Рецепт»
- [ ] OnRouteMenu — Button
- [ ] OnRouteMore — Button «Ещё»
- [ ] OnSearch — TextBox «начните вводить сайт, программу или маршрут...»
- [x] OnSettings — Button «Параметры»
- [ ] OnWatch — Button «Наблюдение»

### ServerPickerWindow.xaml (3)
- [ ] OnPick — Button
- [ ] OnSearch — TextBox «найти сервер или страну»
- [ ] OnStar — Button «В быструю смену»

### StatusView.xaml (11)
- [ ] OnCaptureMenu — Button «—»
- [ ] OnGameFilter — ToggleButton «Game Filter»
- [ ] OnPresetMenu — Button «—»
- [ ] OnServerMenu — Button «—»
- [ ] OnStar — Button «★ Звезда»
- [ ] OnSupport — Button «Поддержать»
- [ ] OnSupportHide — Button «Скрыть и больше не показывать»
- [ ] OnTelegram — Button «Новости»
- [ ] OnTgAddress — Button «Скопировать ссылку для Telegram»
- [ ] OnTgAlways — ToggleButton «Держать включенным»
- [ ] OnTgAuto — ToggleButton «Подбирать мосты автоматически»

### SubscriptionAddWindow.xaml (6)
- [ ] OnAdd — Button «Добавить»
- [ ] OnCancel — Button «Отмена»
- [ ] OnFromClipboard — Button «Из буфера обмена»
- [ ] OnFromFile — Button «Из файла или QR-картинки…»
- [ ] OnKind — RadioButton «Ключи»
- [ ] OnKind — RadioButton «Подписка (ссылка)»

### SubscriptionEditWindow.xaml (2)
- [ ] OnCancel — Button «Не менять»
- [ ] OnSave — Button «Сохранить»

### TargetPicker.xaml (3)
- [ ] OnAccept — Button «Выбрать»
- [ ] OnCancel — Button «Не проверять»
- [ ] OnServiceChosen — ListBox «Сервисы»

### TgProxyView.xaml (11)
- [ ] OnAlways — ToggleButton «Держать прокси включённым»
- [ ] OnAutoTune — ToggleButton «Подбирать мосты автоматически»
- [ ] OnCfWait — Button «Сколько ждать Cloudflare»
- [ ] OnConnect — Button «Подключить в Telegram»
- [ ] OnCopy — Button «Скопировать ссылку»
- [ ] OnDirectMain — ToggleButton «Напрямую к DC2 и DC4»
- [ ] OnDirectOther — ToggleButton «Напрямую к DC1, DC3 и DC5»
- [ ] OnTune — Button «Проверить сейчас»
- [ ] OnWorker — Button «Запомнить»
- [ ] OnWorkerClear — Button «Удалить свой мост»
- [ ] OnWorkerCode — Button «Скопировать код моста»

### ThemeEditorWindow.xaml (9)
- [ ] OnAlpha — Slider «Прозрачность блоков»
- [ ] OnCancel — Button «Отмена»
- [ ] OnFix — Button «Исправить плохо читаемое»
- [ ] OnLight — ToggleButton «Светлая тема»
- [ ] OnName — TextBox «Название темы»
- [ ] OnPick — Button «Цвет акцента»
- [ ] OnPick — Button «Цвет текста»
- [ ] OnPick — Button «Цвет фона»
- [ ] OnSave — Button «Сохранить»

### TunnelSettingsWindow.xaml (19)
- [ ] OnCheckSetting — ComboBox
- [ ] OnClearMemory — Button «Стереть»
- [ ] OnClose — Button «Готово»
- [ ] OnDeadPool — ToggleButton «Если в группе никто не отвечает — идти через общий»
- [ ] OnFakeIpMemory — ToggleButton «Помнить подставные адреса после перезапуска»
- [ ] OnFragment — ComboBox
- [ ] OnHideVpn — ToggleButton «Скрывать VPN от российских приложений»
- [ ] OnKillDirect — RadioButton «Пускать напрямую»
- [ ] OnKillStop — RadioButton «Не пускать сайты напрямую»
- [x] OnMeasureOnStart — ToggleButton «Замерять серверы при запуске»
- [ ] OnPingChoice — ComboBox
- [ ] OnPingOwn — Button «Запомнить»
- [ ] OnPingOwnKey — TextBox «http://адрес/generate_204»
- [ ] OnRefreshNoLive — ToggleButton «Перечитывать подписку, если живых серверов не оста»
- [ ] OnReplace — ToggleButton «Если сервер замолчал — сменить на другой сам»
- [ ] OnRussian — ToggleButton «Всё через VPN, без исключений»
- [ ] OnSelective — ToggleButton «Группы серверов»
- [ ] OnStable — ToggleButton «Стабильные серверы выше в списке»
- [ ] OnVerify — ToggleButton «Проверять, что VPN пропускает трафик»

### UpdateApplyWindow.xaml (5)
- [ ] OnAsIs — Button «Запустить в таком виде»
- [ ] OnJournal — Button «Открыть журнал»
- [ ] OnOpenNow — Button «Открыть сейчас»
- [ ] OnRetry — Button «Попробовать снова»
- [ ] OnRollBack — Button «Вернуть старую версию»

### UpdatePanel.xaml (3)
- [ ] OnInstall — Button «Установить»
- [ ] OnLater — Button «Не сейчас»
- [ ] OnNotes — Button «Что изменилось»

### UpdateProgressWindow.xaml (1)
- [ ] OnCancel — Button «Отменить»

### UpdateWindow.xaml (3)
- [ ] OnInstall — Button «Обновить сейчас»
- [ ] OnLater — Button «Позже»
- [ ] OnSkip — Button «Пропустить эту версию»

### VpnView.xaml (26)
- [ ] OnAddToggle — Button «Добавить»
- [ ] OnAetherRuPreset — Button «Пресет для сетей РФ»
- [ ] OnAetherUdpProbe — Button «Проба прямого UDP до краёв Cloudflare»
- [ ] OnCheckWarp — Button «Замерить WARP»
- [ ] OnChoose — Button «Выбрать»
- [ ] OnFolder — Button «Раскрыть или свернуть подписку»
- [x] OnMeasure — Button «Замерить все»
- [ ] OnMore — Button «Ещё»
- [ ] OnMoreServers — Button
- [ ] OnNewPool — Button «Создать группу»
- [ ] OnPickPath — RadioButton «VPN по подписке»
- [ ] OnPickPath — RadioButton «WARP — если VPN нет»
- [ ] OnPoolFolder — Button «Раскрыть или свернуть группу»
- [ ] OnPoolMore — Button «Ещё»
- [ ] OnPoolServerRemove — Button «убрать»
- [ ] OnQuick — Button
- [ ] OnRefreshOne — Button «Обновить»
- [ ] OnServerMenu — Button «Ещё»
- [x] OnSettings — Button «Параметры»
- [ ] OnShowAll — Button «Раскрыть все»
- [ ] OnStar — Button «В быструю смену»
- [ ] OnSubSearch — TextBox «найти сервер или страну»
- [ ] OnWarpCountryMenu — Button «Страна выхода WARP»
- [ ] OnWarpFile — Button «Свой файл WARP…»
- [ ] OnWarpFileRemove — Button «Вернуть встроенный»
- [ ] OnWarpWaysForget — Button «Стереть память транспортов WARP»

### WatchView.xaml (10)
- [ ] OnClear — Button «Стереть список»
- [ ] OnDetailsClose — Button «Свернуть»
- [ ] OnPower — Button «Запустить»
- [ ] OnProcessClear — Button «Показать все программы»
- [ ] OnRoute — RadioButton «Все»
- [ ] OnRoute — RadioButton «Десинк»
- [ ] OnRoute — RadioButton «Напрямую»
- [ ] OnRoute — RadioButton «Через VPN»
- [ ] OnRowMenu — Button
- [ ] OnSearch — TextBox «поиск по сайту или программе»

### WhatsNewWindow.xaml (2)
- [ ] OnAll — Button «Все изменения»
- [ ] OnOk — Button «Понятно»

## 02.01 — эволюция пресетов и пробник UDP (по коду, без живого движка)

Сделано в ветке `zephyron` (см. TODO.md, раздел 02.01). Проверка — тесты
на Linux и CI на Windows; живой движок winws2 на Windows не запускался.

- [x] Core на Linux: 3115 из 3172; 57 неудач — прежние Windows-only
      (пути `C:\`, schtasks, WFP, ETW), новых нет.
- [x] CI на Windows (`fb30574`, `86790bd`, `6ab2ef6`): сборка и окно с
      `-warnaserror` — 0 предупреждений, тесты зелёные.
- [x] Немутант == пресет: тест `EvolutionRoundTripTests` собирает командную
      строку winws2 из файла и из немутантной особи по всем 81 пресету —
      совпадает (до правки не совпадала у «general ALT*» и Ultimate Riot).
- [x] Генофонд: по разбору lua-модулей поставки 2.0.10-evo.5 (32 файла)
      `ipfrag2` не объявлен ни в одном, `white_sandwich`/`flood_white`/
      `ttl_ladder`/`seqovl_white` — только в zapret-16kb.lua, который не
      подключает ни один пресет; `tls_teamspeak`, `tls_steam_chat`,
      `tls_steamstatic`, `tls_awswaf` объявляют 10 пресетов из 81.
- [ ] Живая проверка эволюции на Windows (чек-лист — TODO.md, «Осталось на
      потом»): журнал генофонда, карточка «База → победитель», отсутствие
      файла «Evolved» при отсутствии улучшений, инспектор изменений без
      фиктивных записей.
- [ ] Живая проверка пробника UDP на сети с порезкой UDP — краёв на 443
      стало пять, лимит восемь; вердикт «доходит» не должен появляться на
      сети, где UDP реально порезан (контроль TCP по 443 остаётся).
- [ ] Режим «Не отключать интернет во время замеров» (выключен по
      умолчанию): включать осознанно — кандидат меряется вместе с работающим
      обходом; подтвердить на живой сети, что с выключенным режимом база
      действительно «молчит» там, где раньше «отвечала».

## 02.01 — выпуск 2.0.10-evo.6

- [x] CI на Windows для `95ebc9c` (run 53192432223): сборка и окно с
      `-warnaserror` — 0 предупреждений; Core 3185 из 3185, окно 431 из 431.
- [x] Workflow `release` (run 53193279196) на `95ebc9c`: движки сверены по
      хешам (sing-box 1.14.3-extended-2.7.3, aether 2.5.0, tg-ws-proxy 2.8.2,
      dnscrypt-proxy 2.1.21, winws2 `b67efa7f…`), архив собран и опубликован.
- [x] Архив скачан: SHA-256 `83882e18…bef2502` совпал с `digest` актива и с
      разделом сверки в заметках; `Zephyron.exe` 176 489 813 байт
      (`cf5f98f5…`), версия 2.0.10-evo.6; `aether.exe` побайтно равен
      официальному v2.5.0; личных файлов и `runtime/` нет; `shipped-files.txt`
      на месте (832 строки).
- [x] Заметки выпуска — только раздел 2.0.10-evo.6 плюс подвал сверки
      (`release_notes.py`), без разделов прежних версий.
- [!] Первый прогон выпуска (run 53192918964) упал на `gh release create` с
      `HTTP 500` со стороны GitHub, оставив тег `v2.0.10-evo.6` без выпуска.
      Тег удалён вручную, повторный прогон прошёл. Если повторится — проверить
      `git/refs/tags/<тег>` перед повторным запуском: с осиротевшим тегом
      `gh release create` привязывает выпуск к нему молча.


## 02.01 (вечер) — скорость финалистам, голова пресета в геноме, часы и меню транспортов

Сделано в ветке `zephyron` к выпуску 2.0.10-evo.7 (TODO.md, раздел «Сделано
(02.01, вечер)»). Проверка — тесты на Linux и CI на Windows; живой движок
winws2 и окно на Windows не запускались.

- [x] Core на Linux: полный прогон — те же 57 Windows-only неудач, что в
      базе (`tmp/baseline` 02.01), новых нет. Новые группы:
      `EvolutionThroughputFinalistsTests` (8), `EvolutionHeadGeneTests` (22),
      `EvolutionClockTests` (17), `WarpWayMemoryTests` +5.
- [x] Дефект экспорта подтверждён на старом коде: со старым `PresetExporter`
      поставляемый пресет экспортируется и перечитывается с 19 секциями
      вместо 20 (первая секция тела без `--new` сливалась с профилем
      головы). С новым — число секций и командная строка совпадают по всем
      81 пресетам (`ExportedFile_OfUnmutatedIndividual_RunsTheSameLine`).
- [x] Шкалы фитнеса: со всеми измерёнными компонентами формула прежняя
      (`MeasuredComponents_KeepTheOldFormula`: 0,837); без скорости идеальная
      особь набирает 100 % (порог схождения достижим); замедленный финалист
      теряет не меньше 0,15 балла; ключ кэша различает шкалы.
- [x] Сборки `Zephyron.sln` и `gui/Zephyron.Gui.sln` с `-warnaserror` —
      0 предупреждений.
- [ ] Живая проверка эволюции на Windows (чек-лист — TODO.md, «Эволюция —
      живая проверка», пункты 1–6): в журнале поколений нет строк
      «Скорость: …» до финала (в поколениях скорость не меряется), у
      победителя в таблице проб скорость появляется; строка часов под фазой
      растёт и остаток сокращается; файл «Evolved» открывается списком с тем
      же числом секций, что исходный.
- [ ] Живая проверка сторожа с политикой стран: при `exit-loc` и включённом
      WARP журнал сторожа после трёх промахов пишет, что прямой WireGuard
      отложен напоследок, а меню «Транспорт» помечает WireGuard
      предупреждением.

## 02.01 (вечер) — выпуск 2.0.10-evo.7

- [x] CI на Windows для `ef7694f` (run 53287792757): сборка и окно с
      `-warnaserror` — 0 предупреждений; Core 3237 из 3237, окно 433 из 433.
- [x] Workflow `release` (run 53288318468) на `ef7694f`: движки сверены по
      хешам, архив собран и опубликован с первого прогона.
- [x] Архив скачан: SHA-256 `34a76e94…ce0d32` совпал с `digest` актива и с
      подвалом заметок; `Zephyron.exe` 176 494 933 байт (`865bbf29…`),
      версия 2.0.10-evo.7; `aether.exe` побайтно равен официальному v2.5.0
      (`c6d9c4d0…`); `winws2.exe` — `b67efa7f…`; личных файлов и `runtime/`
      нет; `shipped-files.txt` на месте (832 строки).
- [x] Заметки выпуска на странице — раздел 2.0.10-evo.7 плюс подвал сверки.

## 02.01 (поздний вечер) — почему гаснет aether: диагностика в окне

- [x] Живая проверка движка v2.5.0 на Linux (`tmp/aether-fail`): недостижимый
      узел MASQUE (`--peer 192.0.2.1:443`) — движок живёт, «tunnel startup
      timed out after 30s; reconnecting», выхода нет за 90 с; мёртвый
      посредник (`--upstream socks5://127.0.0.1:9`) при готовой записи —
      пересканивает края, выхода нет за 60 с; тот же посредник без записи —
      «Error: api: registration: io: Connection refused», код 1 через 8 с.
- [x] Строка «Error: api: registration: …» распознаётся как отказ в любом
      регистре (`AetherExitAdviceTests`); «процесс исчез» несёт код, время
      жизни и три строки (`EngineExitDescriptionTests`).
- [x] Сборки `Zephyron.sln` и `gui/Zephyron.Gui.sln` с `-warnaserror` —
      0 предупреждений.
- [ ] Живая проверка на Windows: журнал «WARP (aether)» в разделе «Все»;
      при отказе регистрации — строка «не запустился — … : Error: api:
      registration …» с советом; при исчезновении процесса — код выхода и
      последние строки движка в «Программа».

## 02.01 (поздний вечер) — выпуск 2.0.10-evo.8

- [x] CI на Windows для `4ce954d` (run 53299032840): сборка и окно с
      `-warnaserror` — 0 предупреждений; Core 3254 из 3254, окно 436 из 436.
- [x] Workflow `release` (run 53299505531) на `4ce954d`: движки сверены по
      хешам, архив собран и опубликован с первого прогона.
- [x] Архив скачан: SHA-256 `ca1244c9…45af5c` совпал с `digest` актива и с
      подвалом заметок; `Zephyron.exe` 176 494 933 байт (`cda70433…`),
      версия 2.0.10-evo.8; `aether.exe` побайтно равен официальному v2.5.0
      (`c6d9c4d0…`); `winws2.exe` — `b67efa7f…`; личных файлов и `runtime/`
      нет; `shipped-files.txt` на месте (832 строки).
- [x] Заметки выпуска на странице — раздел 2.0.10-evo.8 плюс подвал сверки.
