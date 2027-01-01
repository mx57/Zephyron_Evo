using System.Net;
using System.Net.Sockets;
using Zephyron.Subscriptions;
using Zephyron.Supervisor;
using Xunit;

namespace Zephyron.Core.Tests;

/// <summary>
/// Пробник UDP до краёв Cloudflare: форма пакета-пробника, распознавание
/// Version Negotiation, живость по петле и края из записей движка.
/// </summary>
public sealed class AetherUdpProbeTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(400);

    private static string TempDir() => Path.Combine(Path.GetTempPath(), "aether-probe-" + Guid.NewGuid().ToString("N"));

    private static IPEndPoint Loopback(int port) => new(IPAddress.Loopback, port);

    // ── Пакет-пробник и ответ Version Negotiation ────────────────────────

    [Fact]
    public void Probe_datagram_is_a_long_header_with_reserved_version()
    {
        var dcid = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var scid = new byte[] { 9, 8, 7, 6, 5 };

        var packet = AetherUdpProbe.VersionProbeDatagram(dcid, scid);

        Assert.Equal(0xC0, packet[0]);                                    // длинный заголовок (Initial)
        Assert.Equal(new byte[] { 0x1A, 0x2A, 0x3A, 0x4A }, packet[1..5]); // зарезервированная версия
        Assert.Equal(8, packet[5]);                                       // длина DCID
        Assert.Equal(dcid, packet[6..14]);
        Assert.Equal(5, packet[14]);                                      // длина SCID
        Assert.Equal(scid, packet[15..20]);
    }

    [Fact]
    public void Probe_datagram_is_padded_to_the_quic_minimum()
    {
        // RFC 9000 §5.2.2: сервер не отвечает Version Negotiation на пакет
        // короче 1200 байт. Живая проверка 31.12: 20-байтовый пакет края
        // Cloudflare не удостаивали ответом даже при рабочем UDP.
        Assert.Equal(1200, AetherUdpProbe.ProbeDatagramSize);
        Assert.Equal(AetherUdpProbe.ProbeDatagramSize, AetherUdpProbe.VersionProbeDatagram().Length);
        Assert.Equal(AetherUdpProbe.ProbeDatagramSize, AetherUdpProbe.VersionProbeDatagram(new byte[8], new byte[5]).Length);
    }

    [Theory]
    [InlineData("DE00000000000504030201")]   // ответ живого QUIC-сервера: версия 0
    [InlineData("DE0000000000050403020101")]  // и с версиями в списке
    public void Version_negotiation_answers_are_recognized(string hex)
    {
        Assert.True(AetherUdpProbe.LooksVersionNegotiation(Convert.FromHexString(hex)));
    }

    [Theory]
    [InlineData("40000000")]                 // короткий заголовок
    [InlineData("DE00000001")]                // версия не ноль
    [InlineData("DE0000")]                    // обрывок
    [InlineData("")]
    public void Other_packets_are_not_version_negotiation(string hex)
    {
        Assert.False(AetherUdpProbe.LooksVersionNegotiation(Convert.FromHexString(hex)));
    }

    // ── Живость UDP по петле: отвечает или молчит ────────────────────────

    [Fact]
    public async Task Udp_is_alive_when_edge_answers()
    {
        using var edge = new UdpClient(Loopback(0));

        var endpoint = (IPEndPoint)edge.Client.LocalEndPoint!;
        var answering = Task.Run(async () =>
        {
            var received = await edge.ReceiveAsync();

            // Ответ Version Negotiation: длинный заголовок, версия 0, дальше
            // эхо нашего идентификатора.
            var reply = new byte[] { 0xDE, 0, 0, 0, 0, 8 }.Concat(received.Buffer[6..14]).ToArray();
            await edge.SendAsync(reply, received.RemoteEndPoint);
        });

        Assert.True(await AetherUdpProbe.UdpAliveAsync([endpoint], Wait));

        await answering;
    }

    [Fact]
    public async Task Udp_is_dead_when_edge_silent()
    {
        // Живой, но молчащий край — так выглядит порезка UDP: пакет ушёл, ответа нет.
        using var edge = new UdpClient(Loopback(0));
        var endpoint = (IPEndPoint)edge.Client.LocalEndPoint!;

        Assert.False(await AetherUdpProbe.UdpAliveAsync([endpoint], Wait));
    }

    [Fact]
    public async Task Udp_probes_edges_in_parallel_and_stops_at_first_answer()
    {
        // Молчащий край идёт первым: последовательный обход ждал бы его полный
        // срок, параллельный отвечает сразу, как только ответил второй край.
        using var silent = new UdpClient(Loopback(0));
        var dead = (IPEndPoint)silent.Client.LocalEndPoint!;

        using var edge = new UdpClient(Loopback(0));
        var live = (IPEndPoint)edge.Client.LocalEndPoint!;

        var answering = Task.Run(async () =>
        {
            var received = await edge.ReceiveAsync();
            await Task.Delay(50);
            await edge.SendAsync(new byte[] { 0xDE, 0, 0, 0, 0, 8, 1, 2, 3, 4, 5, 6, 7, 8 }, received.RemoteEndPoint);
        });

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(await AetherUdpProbe.UdpAliveAsync([dead, live], TimeSpan.FromSeconds(1)));
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(600), $"проба заняла {watch.Elapsed.TotalMilliseconds:0} мс");

        await answering;
    }

    [Fact]
    public async Task Udp_is_dead_when_edge_replies_with_garbage()
    {
        using var edge = new UdpClient(Loopback(0));
        var endpoint = (IPEndPoint)edge.Client.LocalEndPoint!;

        var answering = Task.Run(async () =>
        {
            var received = await edge.ReceiveAsync();

            // Старый ложный признак — короткий обрывок без Version Negotiation.
            await edge.SendAsync(new byte[] { 0xDE, 0, 0, 0, 0, 0 }, received.RemoteEndPoint);
        });

        Assert.False(await AetherUdpProbe.UdpAliveAsync([endpoint], Wait));

        await answering;
    }

    [Fact]
    public async Task Udp_waits_for_version_negotiation_after_garbage()
    {
        using var edge = new UdpClient(Loopback(0));
        var endpoint = (IPEndPoint)edge.Client.LocalEndPoint!;

        var answering = Task.Run(async () =>
        {
            var received = await edge.ReceiveAsync();

            await edge.SendAsync(new byte[] { 0xDE, 0, 0, 0, 0, 0 }, received.RemoteEndPoint);
            await Task.Delay(30);
            await edge.SendAsync(new byte[] { 0xDE, 0, 0, 0, 0, 8, 1, 2, 3, 4, 5, 6, 7, 8 }, received.RemoteEndPoint);
        });

        Assert.True(await AetherUdpProbe.UdpAliveAsync([endpoint], Wait));

        await answering;
    }

    [Fact]
    public async Task Udp_is_alive_when_the_edge_answers_only_a_repeat()
    {
        // Край отвечает не на каждый пакет (живая проверка 31.12: лимит
        // Version Negotiation). Первый пакет пропадает, второй получает ответ —
        // без повторов живой UDP был бы объявлен мёртвым.
        using var edge = new UdpClient(Loopback(0));
        var endpoint = (IPEndPoint)edge.Client.LocalEndPoint!;

        var answering = Task.Run(async () =>
        {
            var dropped = await edge.ReceiveAsync();
            Assert.True(dropped.Buffer.Length >= 1200, "первый пакет — без паддинга");
            var received = await edge.ReceiveAsync();
            var reply = new byte[] { 0xDE, 0, 0, 0, 0, 8 }.Concat(received.Buffer[6..14]).ToArray();
            await edge.SendAsync(reply, received.RemoteEndPoint);
        });

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(await AetherUdpProbe.UdpAliveAsync([endpoint], TimeSpan.FromSeconds(2)));
        watch.Stop();

        // Повтор — не сразу, но и не в конце срока: 300 мс от первого пакета.
        Assert.True(watch.Elapsed >= AetherUdpProbe.ResendInterval - TimeSpan.FromMilliseconds(50), $"ответили слишком рано: {watch.Elapsed.TotalMilliseconds:0} мс");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"ждали слишком долго: {watch.Elapsed.TotalMilliseconds:0} мс");

        await answering;
    }

    [Fact]
    public async Task Udp_silent_edge_is_asked_again_until_the_deadline()
    {
        // Молчащий край получает не один пакет, а повторы до конца срока.
        using var edge = new UdpClient(Loopback(0));
        var endpoint = (IPEndPoint)edge.Client.LocalEndPoint!;

        int received = 0;
        var counting = Task.Run(async () =>
        {
            while (true)
            {
                var packet = await edge.ReceiveAsync();
                Assert.True(packet.Buffer.Length >= 1200, "повтор — без паддинга");
                Interlocked.Increment(ref received);
            }
        });

        Assert.False(await AetherUdpProbe.UdpAliveAsync([endpoint], TimeSpan.FromMilliseconds(700)));

        Assert.InRange(received, 2, 4);
    }

    [Fact]
    public async Task Udp_probe_honours_cancellation()
    {
        using var edge = new UdpClient(Loopback(0));
        var endpoint = (IPEndPoint)edge.Client.LocalEndPoint!;
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AetherUdpProbe.UdpAliveAsync([endpoint], TimeSpan.FromSeconds(1), cancel.Token));
    }

    // ── Полная проба: вердикт отличает порезку UDP от недоступности ─────

    [Fact]
    public async Task Silent_udp_with_live_tcp_is_reported_as_udp_cut()
    {
        using var udp = new UdpClient(Loopback(0));
        var endpoint = (IPEndPoint)udp.Client.LocalEndPoint!;

        using var tcp = new TcpListener(IPAddress.Loopback, endpoint.Port);
        tcp.Start();

        var result = await AetherUdpProbe.CheckAsync(endpoints: [endpoint], timeout: Wait, tcpEndpoints: [endpoint]);

        Assert.False(result.UdpAlive);
        Assert.True(result.TcpAlive);
        Assert.True(result.LooksUdpCut);
        Assert.Contains("режется именно UDP", string.Join(' ', AetherUdpProbe.Describe(result)));
    }

    [Fact]
    public async Task Silent_udp_and_tcp_is_not_reported_as_udp_cut()
    {
        // Всё молчит — до Cloudflare не пройти вовсе, про порезку UDP сказать нельзя.
        using var udp = new UdpClient(Loopback(0));
        var endpoint = (IPEndPoint)udp.Client.LocalEndPoint!;

        var result = await AetherUdpProbe.CheckAsync(endpoints: [endpoint], timeout: Wait, tcpEndpoints: [endpoint]);

        Assert.False(result.UdpAlive);
        Assert.False(result.TcpAlive);
        Assert.False(result.LooksUdpCut);
        Assert.Contains("дело не только в UDP", string.Join(' ', AetherUdpProbe.Describe(result)));
    }

    [Fact]
    public async Task Answering_udp_does_not_need_the_tcp_control()
    {
        using var edge = new UdpClient(Loopback(0));
        var endpoint = (IPEndPoint)edge.Client.LocalEndPoint!;

        var answering = Task.Run(async () =>
        {
            var received = await edge.ReceiveAsync();
            await edge.SendAsync(new byte[] { 0xDE, 0, 0, 0, 0, 8, 1, 2, 3, 4, 5, 6, 7, 8 }, received.RemoteEndPoint);
        });

        var result = await AetherUdpProbe.CheckAsync(endpoints: [endpoint], timeout: Wait);

        Assert.True(result.UdpAlive);
        Assert.Null(result.TcpAlive);
        Assert.False(result.LooksUdpCut);
        Assert.Contains("доходит", string.Join(' ', AetherUdpProbe.Describe(result)));

        await answering;
    }

    // ── Края пробника: записи движка и запасные адреса ───────────────────

    [Fact]
    public void Assigned_endpoints_are_read_from_identity_and_lastconn()
    {
        var dir = TempDir();
        Directory.CreateDirectory(dir);

        File.WriteAllText(Path.Combine(dir, "aether-masque.toml"),
            "device_id = \"x\"\nassigned_endpoint = \"162.159.192.7:2408\"\n");
        File.WriteAllText(Path.Combine(dir, "aether-masque-lastconn.toml"),
            "assigned_endpoint = \"162.159.193.9:443\"\n");
        File.WriteAllText(Path.Combine(dir, "aether.toml"), "wg_private_key = \"x\"\n");

        var endpoints = AetherIdentity.AssignedEndpoints(dir);

        // Порядок файлов в каталоге отдан файловой системе — проверяем состав.
        Assert.Equal(2, endpoints.Count);
        Assert.Contains("162.159.192.7:2408", endpoints);
        Assert.Contains("162.159.193.9:443", endpoints);
    }

    [Fact]
    public void Assigned_endpoints_without_the_dir_are_empty()
    {
        Assert.Empty(AetherIdentity.AssignedEndpoints(Path.Combine(TempDir(), "нет-каталога")));
    }

    [Fact]
    public void Edges_take_records_first_and_fall_back_to_defaults()
    {
        var dir = TempDir();
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "aether-masque.toml"), "assigned_endpoint = \"162.159.192.7:2408\"\n");

        var edges = AetherUdpProbe.Edges(dir);

        Assert.Equal("162.159.192.7:2408", edges[0].ToString());
        Assert.Equal(8, edges.Count);  // край из записи + запасные, без повторов

        foreach (var fallback in AetherUdpProbe.DefaultEdges)
            Assert.Contains(fallback, edges);
    }

    [Fact]
    public void Edges_ignore_garbage_endpoints()
    {
        var dir = TempDir();
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "aether-masque.toml"), "assigned_endpoint = \"не адрес\"\n");

        var edges = AetherUdpProbe.Edges(dir);

        Assert.Equal(7, edges.Count);
        Assert.All(edges, edge => Assert.Equal(AddressFamily.InterNetwork, edge.AddressFamily));
    }

    [Fact]
    public void Spare_443_edges_always_reach_the_probe()
    {
        // Восемь назначенных краёв на 2408 не должны вытеснить запасные на 443 —
        // живьём отвечают только они.
        var dir = TempDir();
        Directory.CreateDirectory(dir);
        // По записи движка на файл — как в runtime/aether.
        foreach (var i in Enumerable.Range(1, 8))
            File.WriteAllText(Path.Combine(dir, $"aether-{i}.toml"), $"assigned_endpoint = \"162.159.193.{i}:2408\"\n");

        var edges = AetherUdpProbe.Edges(dir);

        Assert.Equal(8, edges.Count);
        Assert.Equal(4, edges.Count(e => e.Port == 443));
        Assert.Equal(4, edges.Count(e => e.Port == 2408));
        Assert.All(edges.Take(4), edge => Assert.Equal(2408, edge.Port));  // края движка — первыми
    }

    [Fact]
    public void Default_edges_are_the_warp_ranges()
    {
        Assert.Equal(
            new[]
            {
                "162.159.198.2:443", "162.159.192.1:443", "162.159.198.1:443", "162.159.198.4:443", "188.114.96.1:443",
                "162.159.192.1:2408", "162.159.198.2:2408"
            },
            AetherUdpProbe.DefaultEdges.Select(edge => edge.ToString()));
        Assert.Equal(5, AetherUdpProbe.DefaultEdges.Count(edge => edge.Port == 443));
    }

    // ── TCP-контроль: HTTPS-порт 443, а не UDP-порт 2408 ─────────────────

    [Fact]
    public void Tcp_control_moves_edge_addresses_to_port_443()
    {
        // Порт 2408 по TCP у Cloudflare закрыт: контроль должен идти на 443.
        var edges = new[]
        {
            new IPEndPoint(IPAddress.Parse("162.159.192.1"), 2408),
            new IPEndPoint(IPAddress.Parse("162.159.192.1"), 443),
            new IPEndPoint(IPAddress.Parse("162.159.192.7"), 2408),
        };

        var control = AetherUdpProbe.TcpControlEndpoints(edges);

        Assert.Equal(new[] { "162.159.192.1:443", "162.159.192.7:443" }, control.Select(endpoint => endpoint.ToString()));
    }

    [Fact]
    public void Tcp_control_for_default_edges_has_only_https_addresses()
    {
        var control = AetherUdpProbe.TcpControlEndpoints(AetherUdpProbe.DefaultEdges);

        Assert.Equal(
            new[] { "162.159.198.2:443", "162.159.192.1:443", "162.159.198.1:443", "162.159.198.4:443", "188.114.96.1:443" },
            control.Select(endpoint => endpoint.ToString()));
    }

    [Fact]
    public async Task Tcp_is_alive_when_at_least_one_control_endpoint_answers()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var live = (IPEndPoint)listener.LocalEndpoint;

        using var silent = new UdpClient(Loopback(0));
        var dead = (IPEndPoint)silent.Client.LocalEndPoint!;

        Assert.True(await AetherUdpProbe.TcpAliveAsync([dead, live], Wait));
        Assert.False(await AetherUdpProbe.TcpAliveAsync([dead], Wait));
    }

    [Fact]
    public async Task Check_with_silent_udp_and_live_control_reports_udp_cut()
    {
        // UDP-порт 2408 молчит и по TCP (как у настоящего края), но HTTPS-контроль
        // в этом тесте подменён живым адресом — вердикт «режется UDP».
        using var udp = new UdpClient(Loopback(0));
        var edge = (IPEndPoint)udp.Client.LocalEndPoint!;

        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var control = (IPEndPoint)tcp.LocalEndpoint;

        var result = await AetherUdpProbe.CheckAsync(endpoints: [edge], timeout: Wait, tcpEndpoints: [control]);

        Assert.False(result.UdpAlive);
        Assert.True(result.TcpAlive);
        Assert.True(result.LooksUdpCut);
    }
}
