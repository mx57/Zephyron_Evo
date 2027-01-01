using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Zephyron.Subscriptions;

namespace Zephyron.Supervisor;

/// <summary>Итог пробника UDP: какие края проверены и кто отвечал.</summary>
/// <param name="Probed">Проверенные адреса краёв Cloudflare.</param>
/// <param name="UdpAlive">Ответил ли хоть один край по UDP (Version Negotiation).</param>
/// <param name="TcpAlive">Жив ли TCP до первого края; <c>null</c> — не проверялся (UDP и так жив).</param>
public sealed record AetherUdpProbeResult(
    IReadOnlyList<string> Probed,
    bool UdpAlive,
    bool? TcpAlive)
{
    /// <summary>UDP молчит, а TCP до края жив — режут, похоже, именно UDP.</summary>
    public bool LooksUdpCut => !UdpAlive && TcpAlive == true;
}

/// <summary>
/// Лёгкий пробник прямого UDP до краёв Cloudflare: QUIC-пакет с
/// зарезервированной версией, на который сервер обязан ответить
/// Version Negotiation (RFC 8999).
/// </summary>
/// <remarks>
/// <para>
/// Замер 19.12 (docs/aether.md §5.6): на сетях с порезкой UDP прямой WireGuard
/// и классический WARP-in-WARP мертвы, а память транспортов узнаёт об этом
/// только после трёх промахов на каждом. Пробник отвечает на тот же вопрос
/// одним пакетом: дошёл ли UDP до края вообще. Отсюда и эвристика
/// «QUIC мёртв — начинать с TCP-транспортов»: живой TCP при мёртвом UDP
/// означает, что поднимутся только транспорты поверх HTTP/2.
/// </para>
/// <para>
/// Сеть трогается только по явной команде (<c>zy aether probe</c>) или когда
/// сторож WARP уже решил менять способ — тот же принцип, что у
/// <see cref="AetherEgress"/>: без запроса при старте.
/// </para>
/// <para>
/// Ответ узла WireGuard — молчание (такой протокол), поэтому пробник зовёт
/// именно MASQUE-края из записей движка и запасные адреса диапазонов WARP;
/// засчитывается только Version Negotiation (версия 0 в длинном заголовке) от
/// целевого края — случайный пакет на локальный порт не даёт ложного «UDP
/// доходит».
/// </para>
/// <para>
/// Пакет дополнен до 1200 байт (RFC 9000 §5.2.2: сервер не отвечает Version
/// Negotiation на пакет короче 1200 байт) и, пока идёт ожидание, спрашивается
/// снова каждые 300 мс — каждый раз свежим пакетом с новыми идентификаторами
/// (повтор того же пакета край не удостаивает ответом). Живая проверка 31.12
/// на сети с рабочим UDP: 20-байтовый пакет не получил ответа ни разу
/// (0 из 10 проб — ложный вердикт «режется UDP»), полный пакет — не каждый
/// раз (лимит ответов), а с повторами свежим пакетом вердикт «UDP доходит»
/// получен в 8 из 8 проб.
/// Cloudflare режет трафик из диапазонов дата-центров, так что на машинах
/// хостинг-провайдеров пробник может не дождаться ответа при живом UDP —
/// это ограничение среды, а не метода.
/// </para>
/// </remarks>
public static class AetherUdpProbe
{
    /// <summary>Сколько ждать ответа края на один пакет.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    /// <summary>Размер пакета-пробника: минимум RFC 9000, короче сервер не удостаивает ответом.</summary>
    public const int ProbeDatagramSize = 1200;

    /// <summary>Как часто повторять пакет, пока край молчит: ответ приходит не на каждый пакет.</summary>
    public static readonly TimeSpan ResendInterval = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// Запасные края: диапазоны WARP Cloudflare (162.159.192.0/24,
    /// 162.159.198.x, 188.114.96.x) на UDP-порту туннеля 2408 и на 443.
    /// </summary>
    /// <remarks>
    /// Живая проверка 31.12: Version Negotiation прислали только края на 443
    /// (162.159.198.2 и расширенный список ниже — первым же пакетом, медиана 5 мс),
    /// порты 2408 — ни разу. Поэтому запасные на 443 стоят первыми и в
    /// ограниченный список проб входят всегда (<see cref="Edges"/>).
    /// </remarks>
    public static IReadOnlyList<IPEndPoint> DefaultEdges { get; } =
        Endpoints(
            "162.159.198.2:443", "162.159.192.1:443", "162.159.198.1:443", "162.159.198.4:443", "188.114.96.1:443",
            "162.159.192.1:2408", "162.159.198.2:2408");

    /// <summary>Сколько краёв из записей движка идут в пробу.</summary>
    public const int MaxAssignedEdges = 4;

    /// <summary>Всего краёв в пробу: назначенные движком плюс запасные.</summary>
    public const int MaxEdges = 8;

    /// <summary>Пакет-пробник с зарезервированной версией 0x1a2a3a4a (RFC 8999) и случайными идентификаторами.</summary>
    public static byte[] VersionProbeDatagram()
    {
        return VersionProbeDatagram(RandomNumberGenerator.GetBytes(8), RandomNumberGenerator.GetBytes(5));
    }

    /// <summary>
    /// Пакет-пробник с заданными идентификаторами: длинный заголовок QUIC
    /// (Initial) с зарезервированной версией — сервер обязан ответить
    /// Version Negotiation. Хвост до <see cref="ProbeDatagramSize"/> —
    /// случайный паддинг: версию сервер не знает и тело не разбирает.
    /// </summary>
    public static byte[] VersionProbeDatagram(ReadOnlySpan<byte> dcid, ReadOnlySpan<byte> scid)
    {
        var packet = new byte[ProbeDatagramSize];

        packet[0] = 0xC0;                       // длинный заголовок, тип Initial
        packet[1] = 0x1A;                        // версия 0x1a2a3a4a — зарезервированная
        packet[2] = 0x2A;
        packet[3] = 0x3A;
        packet[4] = 0x4A;
        packet[5] = (byte)dcid.Length;
        dcid.CopyTo(packet.AsSpan(6, dcid.Length));
        packet[6 + dcid.Length] = (byte)scid.Length;
        scid.CopyTo(packet.AsSpan(7 + dcid.Length, scid.Length));
        RandomNumberGenerator.Fill(packet.AsSpan(7 + dcid.Length + scid.Length));

        return packet;
    }

    /// <summary>
    /// Похоже ли на ответ Version Negotiation: длинный заголовок, версия 0
    /// и хватает места хоть на одну версию в списке.
    /// </summary>
    public static bool LooksVersionNegotiation(ReadOnlySpan<byte> datagram) =>
        datagram.Length >= 9
        && (datagram[0] & 0x80) != 0
        && datagram[1] == 0 && datagram[2] == 0 && datagram[3] == 0 && datagram[4] == 0;

    /// <summary>
    /// Края для пробника: назначенные краям Cloudflare адреса из записей
    /// движка (<see cref="AetherIdentity.AssignedEndpoints"/>) плюс запасные
    /// из диапазонов WARP, без повторов.
    /// </summary>
    /// <param name="workDir">Рабочий каталог движка; <c>null</c> — обычный <c>runtime\aether</c>.</param>
    public static IReadOnlyList<IPEndPoint> Edges(string? workDir = null)
    {
        var edges = new List<IPEndPoint>();

        // Края движка — первые (туннель будет ходить именно к ним), но не все: иначе
        // запасные края на 443, которые отвечают живьём, не доходили до пробы.
        foreach (var raw in AetherIdentity.AssignedEndpoints(workDir ?? AetherIdentity.DefaultDir))
        {
            if (edges.Count >= MaxAssignedEdges)
                break;

            if (TryEndpoint(raw, out var endpoint) && !edges.Exists(e => e.Equals(endpoint)))
                edges.Add(endpoint);
        }

        foreach (var endpoint in DefaultEdges)
        {
            if (edges.Count >= MaxEdges)
                break;

            if (!edges.Exists(e => e.Equals(endpoint)))
                edges.Add(endpoint);
        }

        return edges;
    }

    /// <summary>
    /// Доходит ли прямой UDP хоть до одного края: пакет-пробник каждому и
    /// ответ Version Negotiation от целевого края считается «живым».
    /// </summary>
    public static async Task<bool> UdpAliveAsync(
        IReadOnlyList<IPEndPoint> endpoints,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (endpoints.Count == 0)
            return false;

        cancellationToken.ThrowIfCancellationRequested();

        var wait = timeout ?? Timeout;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = endpoints.Select(endpoint => ProbeUdpAsync(endpoint, wait, linked.Token)).ToList();

        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending).ConfigureAwait(false);
            pending.Remove(done);

            if (await done.ConfigureAwait(false) is { Length: > 0 })
            {
                // Края пробуются разом: первый ответ снимает ожидание остальных,
                // иначе молчащие края держали бы вердикт до конца срока каждый.
                linked.Cancel();

                if (pending.Count > 0)
                    await Task.WhenAll(pending).ConfigureAwait(false);

                return true;
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        cancellationToken.ThrowIfCancellationRequested();

        return false;
    }

    /// <summary>
    /// Жив ли TCP до края: контроль для различия «режут UDP» и «до Cloudflare
    /// не пройти вовсе». Порты 2408 и другие порты WARP по TCP обычно закрыты,
    /// поэтому контроль идёт по HTTPS-порту 443 на адресах краёв (см.
    /// <see cref="TcpControlEndpoints"/>).
    /// </summary>
    public static async Task<bool> TcpAliveAsync(IPEndPoint endpoint, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        await ProbeTcpAsync(endpoint, timeout ?? Timeout, cancellationToken).ConfigureAwait(false);

    /// <summary>Жив ли TCP хотя бы до одного из контрольных адресов; пробы идут разом.</summary>
    public static async Task<bool> TcpAliveAsync(
        IReadOnlyList<IPEndPoint> endpoints,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (endpoints.Count == 0)
            return false;

        var wait = timeout ?? Timeout;
        var results = await Task.WhenAll(endpoints.Select(endpoint => ProbeTcpAsync(endpoint, wait, cancellationToken))).ConfigureAwait(false);

        return results.Any(alive => alive);
    }

    /// <summary>
    /// Контрольные TCP-адреса для пробника: адреса краёв на порту 443, а не на
    /// их UDP-порту (2408/443). Порт 2408 по TCP у Cloudflare закрыт, и старая
    /// проверка первого края давала ложный вердикт «до Cloudflare не пройти» на
    /// сети с порезкой UDP.
    /// </summary>
    public static IReadOnlyList<IPEndPoint> TcpControlEndpoints(IReadOnlyList<IPEndPoint> edges)
    {
        var result = new List<IPEndPoint>();

        foreach (var edge in edges)
        {
            var https = edge.Port == 443 ? edge : new IPEndPoint(edge.Address, 443);

            if (!result.Exists(endpoint => endpoint.Equals(https)))
                result.Add(https);
        }

        return result;
    }

    private static async Task<bool> ProbeTcpAsync(IPEndPoint endpoint, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new TcpClient(endpoint.AddressFamily);
            var connect = client.ConnectAsync(endpoint.Address, endpoint.Port, cancellationToken).AsTask();

            await connect.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);

            return client.Connected;
        }
        catch (Exception ex) when (ex is SocketException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Полная проба: UDP по всем краям, а при молчании — TCP-контроль по HTTPS
    /// (порт 443) на адресах краёв, чтобы отличить порезку UDP от недоступности
    /// Cloudflare.
    /// </summary>
    /// <param name="workDir">Рабочий каталог движка для краёв из записей.</param>
    /// <param name="endpoints">Свои края (для тестов); <c>null</c> — из <see cref="Edges"/>.</param>
    /// <param name="tcpEndpoints">Свои адреса TCP-контроля (для тестов); <c>null</c> — <see cref="TcpControlEndpoints"/>.</param>
    public static async Task<AetherUdpProbeResult> CheckAsync(
        string? workDir = null,
        IReadOnlyList<IPEndPoint>? endpoints = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<IPEndPoint>? tcpEndpoints = null)
    {
        var edges = endpoints ?? Edges(workDir);
        bool udp = await UdpAliveAsync(edges, timeout, cancellationToken);

        bool? tcp = null;

        if (!udp && edges.Count > 0)
            tcp = await TcpAliveAsync(tcpEndpoints ?? TcpControlEndpoints(edges), timeout, cancellationToken).ConfigureAwait(false);

        return new AetherUdpProbeResult([.. edges.Select(edge => edge.ToString())], udp, tcp);
    }

    /// <summary>Строки для <c>zy aether probe</c> и журнала: края, вердикт и что из этого следует.</summary>
    public static IReadOnlyList<string> Describe(AetherUdpProbeResult result)
    {
        var lines = new List<string>
        {
            "края: " + (result.Probed.Count == 0 ? "не определены" : string.Join(", ", result.Probed)),
        };

        if (result.UdpAlive)
        {
            lines.Add("прямой UDP до Cloudflare: доходит — край ответил Version Negotiation; "
                + "UDP-транспорта WARP (WireGuard, HTTP/3) имеют смысл");
        }
        else if (result.TcpAlive == true)
        {
            lines.Add("прямой UDP до Cloudflare: молчит, TCP до края жив — похоже, режется именно UDP. "
                + "QUIC и прямой WireGuard не поднимутся; HTTP/2-транспорта (MASQUE/gool/mim) останутся живыми");
        }
        else if (result.TcpAlive == false)
        {
            lines.Add("прямой UDP до Cloudflare: молчит, и TCP до края не отвечает — до Cloudflare не пройти "
                + "и по TCP: дело не только в UDP");
        }
        else
        {
            lines.Add("прямой UDP до Cloudflare: молчит (TCP-контроль не выполнялся)");
        }

        return lines;
    }

    private static async Task<byte[]?> ProbeUdpAsync(IPEndPoint endpoint, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new UdpClient(endpoint.AddressFamily);
            client.Connect(endpoint);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(timeout);

            await client.SendAsync(VersionProbeDatagram(), cancellationToken);

            // Подключённый сокет отбрасывает пакеты с чужих адресов, а мусор от
            // самого края не засчитываем: ждём Version Negotiation до срока.
            // Пока ждём — спрашиваем снова: край отвечает не на каждый пакет, и
            // одна потеря не должна превращать живой UDP в мёртвый. Каждый
            // повтор — свежий пакет с новыми идентификаторами: повтор того же
            // пакета край, по живой проверке 31.12, не удостаивает ответом.
            // Приём и отправка чередуются в одном потоке: сокет не знает
            // одновременных операций.
            var receive = client.ReceiveAsync(linked.Token).AsTask();
            var resend = Task.Delay(ResendInterval, linked.Token);

            while (true)
            {
                var done = await Task.WhenAny(receive, resend).ConfigureAwait(false);

                linked.Token.ThrowIfCancellationRequested();

                if (done == resend)
                {
                    await client.SendAsync(VersionProbeDatagram(), linked.Token).ConfigureAwait(false);
                    resend = Task.Delay(ResendInterval, linked.Token);
                    continue;
                }

                var received = await receive.ConfigureAwait(false);
                receive = client.ReceiveAsync(linked.Token).AsTask();

                if (LooksVersionNegotiation(received.Buffer))
                {
                    // Незавершённый приём гасим здесь, а не снятием сокета: задача
                    // завершается отменой, а не ошибкой освобождённого сокета.
                    linked.Cancel();
                    return received.Buffer;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // Windows поднимает ConnectionReset по ICMP «порт недостижим» — это то же «не доходит».
            return null;
        }
    }

    private static IReadOnlyList<IPEndPoint> Endpoints(params string[] raw)
    {
        var result = new List<IPEndPoint>();

        foreach (var one in raw)
        {
            if (TryEndpoint(one, out var endpoint))
                result.Add(endpoint);
        }

        return result;
    }

    /// <summary>Адрес края «ip:port» (IPv6 — в квадратных скобках); мусор не разбирается.</summary>
    private static bool TryEndpoint(string? raw, out IPEndPoint endpoint)
    {
        endpoint = new IPEndPoint(IPAddress.None, 0);

        var text = (raw ?? string.Empty).Trim();
        var colon = text.LastIndexOf(':');

        if (colon <= 0 || colon == text.Length - 1)
            return false;

        var host = text[..colon].Trim().Trim('[', ']');

        if (!IPAddress.TryParse(host, out var address))
            return false;

        if (!int.TryParse(text[(colon + 1)..].Trim(), out var port) || port is < 1 or > 65535)
            return false;

        endpoint = new IPEndPoint(address, port);
        return true;
    }
}
