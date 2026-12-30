using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Network;
using Xunit;
using Xunit.Abstractions;

namespace UzakEkran.Agent.Tests;

/// <summary>
/// The agent's signaling socket against a local WebSocket server that plays the control plane.
/// </summary>
public class SignalingReconnectTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly ITestOutputHelper _output;

    public SignalingReconnectTests(ITestOutputHelper output) => _output = output;

    /// <summary>
    /// Regression (18 Dec 2026): the control plane dropped the agent's socket, the agent
    /// connected again and stayed "online" in the panel, but nothing read the new socket.
    /// Every offer from the panel went unanswered until the agent was restarted.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AfterTheServerDropsTheSocket_TheAgentStillAnswers(bool closeFrame)
    {
        using var server = new SignalingServer();
        var client = CreateClient();
        try
        {
            var accepted = server.AcceptAsync();
            Assert.True(await client.ConnectAsync("test-node", server.Url).WaitAsync(Timeout));

            using (var first = await accepted)
            {
                await first.ReceiveAsync("join");
                await first.SendAsync("""{"type":"ping","peerId":"server"}""");
                await first.ReceiveAsync("pong");

                if (closeFrame)
                {
                    await first.CloseAsync();
                }
                else
                {
                    first.Drop();
                }
            }

            // In the field the agent was back after 5 s. Until the server answers, the new
            // socket is not connected, so the old socket's reader stops and only the code
            // that reconnects can start a new one.
            await Task.Delay(TimeSpan.FromSeconds(1));
            using var second = await server.AcceptAsync();
            await second.ReceiveAsync("join");
            await second.SendAsync("""{"type":"ping","peerId":"server"}""");
            var pong = await second.ReceiveAsync("pong");
            Assert.Equal("test-node", pong.GetProperty("peerId").GetString());
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task AMessageLargerThanTheReadBuffer_IsReadWhole()
    {
        using var server = new SignalingServer();
        var client = CreateClient();
        try
        {
            var accepted = server.AcceptAsync();
            Assert.True(await client.ConnectAsync("test-node", server.Url).WaitAsync(Timeout));
            using var connection = await accepted;
            await connection.ReceiveAsync("join");

            // An offer with every codec Chrome supports passes 8 KB.
            var padding = new string('a', 20_000);
            await connection.SendAsync(JsonSerializer.Serialize(new { type = "ping", peerId = "server", payload = new { pad = padding } }));

            await connection.ReceiveAsync("pong");
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    /// <summary>
    /// Regression (23 Dec 2026): the first session after an agent start ran on the connection
    /// made at the start, minutes before, and found no path; the user had to try again. An
    /// offer after a session (a reloaded page) needs a new connection too: the old one cannot
    /// be negotiated again.
    /// </summary>
    [Fact]
    public async Task EveryOffer_GetsAConnectionOfItsOwn()
    {
        using var server = new SignalingServer();
        var log = new RecordingLogger();
        var client = CreateClient(log);
        try
        {
            var accepted = server.AcceptAsync();
            Assert.True(await client.ConnectAsync("test-node", server.Url).WaitAsync(Timeout));
            using var connection = await accepted;
            await connection.ReceiveAsync("join");

            // Counted in closed connections, not in ports: Windows gives a new connection the
            // port that the closed one just released.
            using var panel = CreatePanel();
            await OfferAsync(connection, "user:a:1", panel);
            Assert.Equal(1, log.ConnectionsClosed);
            await OfferAsync(connection, "user:a:2", panel);
            Assert.Equal(2, log.ConnectionsClosed);
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    /// <summary>
    /// The picture does not run through the server: when an account loses this computer, the
    /// agent has to end the session that is up.
    /// </summary>
    [Fact]
    public async Task AnAccountThatLosesTheComputer_LosesItsSession()
    {
        using var server = new SignalingServer();
        var log = new RecordingLogger();
        var client = CreateClient(log);
        try
        {
            var accepted = server.AcceptAsync();
            Assert.True(await client.ConnectAsync("test-node", server.Url).WaitAsync(Timeout));
            using var connection = await accepted;
            await connection.ReceiveAsync("join");
            using var panel = CreatePanel();
            await ConnectAsync(connection, panel); // as user:a:1
            var closed = log.ConnectionsClosed;

            // Another peer's word does not count, and somebody else losing it changes nothing.
            await connection.SendAsync("""{"type":"allowed-users","peerId":"other-node","payload":{"users":[]}}""");
            await connection.SendAsync("""{"type":"allowed-users","payload":{"users":["b","a"]}}""");
            await connection.SendAsync("""{"type":"ping","peerId":"server"}""");
            await connection.ReceiveAsync("pong");
            Assert.Equal(closed, log.ConnectionsClosed);

            await connection.SendAsync("""{"type":"allowed-users","payload":{"users":["b"]}}""");
            await connection.SendAsync("""{"type":"ping","peerId":"server"}""");
            await connection.ReceiveAsync("pong");
            Assert.Equal(closed + 1, log.ConnectionsClosed);

            // Whoever may use it is let in as before.
            using var other = CreatePanel();
            await OfferAsync(connection, "user:b:1", other);
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    /// <summary>
    /// A panel's candidate can reach the agent before its offer. It belongs to that offer's
    /// session, not to the one still running.
    /// </summary>
    [Fact]
    public async Task ACandidateThatOvertakesItsOffer_IsUsedInItsSession()
    {
        using var server = new SignalingServer();
        var client = CreateClient();
        try
        {
            var accepted = server.AcceptAsync();
            Assert.True(await client.ConnectAsync("test-node", server.Url).WaitAsync(Timeout));
            using var connection = await accepted;
            await connection.ReceiveAsync("join");
            using var earlier = CreatePanel();
            await OfferAsync(connection, "user:a:1", earlier);

            // The agent sends its checks to every address it was given.
            using var address = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var port = ((IPEndPoint)address.Client.LocalEndPoint!).Port;
            await connection.SendAsync(JsonSerializer.Serialize(new
            {
                type = "ice-candidate",
                peerId = "user:a:2",
                payload = new { candidate = $"candidate:1 1 udp 2113937151 127.0.0.1 {port} typ host", sdpMid = "0", sdpMLineIndex = 0 },
            }));
            using var panel = CreatePanel();
            await OfferAsync(connection, "user:a:2", panel);

            using var cts = new CancellationTokenSource(Timeout);
            var packet = (await address.ReceiveAsync(cts.Token)).Buffer;
            var user = STUNMessage.ParseSTUNMessage(packet, packet.Length).Attributes
                .Single(a => a.AttributeType == STUNAttributeTypesEnum.Username);
            Assert.StartsWith(panel.GetRtpChannel().LocalIceUser + ":", Encoding.UTF8.GetString(user.Value));
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    /// <summary>
    /// Field (23 Dec 2026): after a private session was closed Windows stayed locked, and the
    /// normal mode showed a colour pattern without a word about why.
    /// </summary>
    [Fact]
    public async Task AScreenWindowsDoesNotShow_IsReportedToThePanel()
    {
        using var server = new SignalingServer();
        var capturer = new FakeCapturer();
        var remote = false;
        var client = CreateClient(capturer: capturer, inRemoteDesktop: () => Volatile.Read(ref remote));
        try
        {
            var accepted = server.AcceptAsync();
            Assert.True(await client.ConnectAsync("test-node", server.Url).WaitAsync(Timeout));
            using var connection = await accepted;
            await connection.ReceiveAsync("join");
            capturer.Raise(placeholder: true);

            using var panel = CreatePanel();
            var (_, told) = await ConnectAsync(connection, panel);

            // Both sides open an "input" channel and each is told, so a state may come twice.
            using var cts = new CancellationTokenSource(Timeout);
            async Task ToldAsync(params byte[] expected)
            {
                byte[] state;
                do state = await told.ReadAsync(cts.Token); while (!state.SequenceEqual(expected));
            }

            Assert.Equal(new byte[] { 0x31, 0, 0 }, await told.ReadAsync(cts.Token));
            capturer.Raise(placeholder: false);
            await ToldAsync(0x31, 1, 0);
            Assert.True(capturer.Watched);
            Assert.False(capturer.PointerDrawnByViewer);

            // A private session takes this Windows session over: nothing in the frames says so.
            Volatile.Write(ref remote, true);
            await ToldAsync(0x31, 1, 1);
            Assert.True(capturer.PointerDrawnByViewer);
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    /// <summary>
    /// A computer with two screens: the panel is told of both, chooses the second one, and from
    /// then on its mouse positions are on that one.
    /// </summary>
    [Fact]
    public async Task ThePanelChoosesAScreen_AndTheMouseGoesThere()
    {
        using var server = new SignalingServer();
        var capturer = new FakeCapturer
        {
            AvailableDisplays = new DisplayInfo[]
            {
                new() { Id = "one", Name = "DELL", Bounds = new RectInt32 { Width = 64, Height = 48 }, IsPrimary = true },
                new() { Id = "two", Name = "", Bounds = new RectInt32 { X = -100, Y = 20, Width = 64, Height = 48 }, IsBuiltIn = true },
            },
        };
        var input = (RecordingInput)DispatchProxy.Create<IInputInjection, RecordingInput>();
        var client = CreateClient(capturer: capturer, input: (IInputInjection)(object)input);
        try
        {
            var accepted = server.AcceptAsync();
            Assert.True(await client.ConnectAsync("test-node", server.Url).WaitAsync(Timeout));
            using var connection = await accepted;
            await connection.ReceiveAsync("join");
            capturer.Raise(placeholder: false);

            using var panel = CreatePanel();
            var (channel, told) = await ConnectAsync(connection, panel);
            using var cts = new CancellationTokenSource(Timeout);
            async Task<JsonElement> ScreensAsync(string shown)
            {
                while (true)
                {
                    var message = await told.ReadAsync(cts.Token);
                    if (message[0] != 0x32) continue;
                    var list = JsonDocument.Parse(message.AsMemory(1)).RootElement;
                    if (list.GetProperty("shown").GetString() == shown) return list;
                }
            }

            var screens = (await ScreensAsync("one")).GetProperty("displays").EnumerateArray().ToList();
            Assert.Equal("""{"id":"one","name":"DELL","x":0,"y":0,"width":64,"height":48,"primary":true,"builtIn":false}""", screens[0].GetRawText());
            Assert.Equal("""{"id":"two","name":"","x":-100,"y":20,"width":64,"height":48,"primary":false,"builtIn":true}""", screens[1].GetRawText());

            // One that is not there (any more) changes nothing.
            channel.send(new byte[] { 0x33, (byte)'x' });
            channel.send(new byte[] { 0x33, (byte)'t', (byte)'w', (byte)'o' });
            Assert.Equal("two", await capturer.Chosen.ReadAsync(cts.Token));
            capturer.Raise(placeholder: false);
            await ScreensAsync("two");

            var move = new byte[9];
            move[0] = 0x01;
            BitConverter.TryWriteBytes(move.AsSpan(1), 10);
            BitConverter.TryWriteBytes(move.AsSpan(5), 5);
            channel.send(move);
            Assert.Equal((-90, 25), await input.Moves.ReadAsync(cts.Token));
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task AnUpdateTheServerAsksFor_IsStarted_OneAPeerSendsIsNot()
    {
        var dir = Directory.CreateTempSubdirectory("uzek-guncelle-").FullName;
        File.WriteAllText(Path.Combine(dir, "guncelle.ps1"), "");
        Directory.CreateDirectory(Path.Combine(dir, "guncelleme"));
        var started = 0;
        using var server = new SignalingServer();
        var client = CreateClient();
        client.AttachSelfUpdate(new SelfUpdate(dir, 7, true, dir, () => { Interlocked.Increment(ref started); return true; }));
        try
        {
            var accepted = server.AcceptAsync();
            Assert.True(await client.ConnectAsync("test-node", server.Url).WaitAsync(Timeout));
            using var connection = await accepted;
            var info = await connection.ReceiveAsync("agent-info");
            Assert.Equal("1.0.7", info.GetProperty("version").GetString());
            Assert.True(info.GetProperty("updatable").GetBoolean());

            // A panel connected to this computer can write on its data channels.
            using var panel = CreatePanel();
            var channel = await panel.createDataChannel("input");
            var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            channel.onopen += () => open.TrySetResult();
            var offer = panel.createOffer();
            await panel.setLocalDescription(offer);
            await connection.SendAsync(JsonSerializer.Serialize(new { type = "offer", peerId = "user:a:1", payload = new { type = "offer", offer.sdp } }));
            var answer = await connection.ReceiveAsync("answer");
            Assert.Equal(SetDescriptionResultEnum.OK, panel.setRemoteDescription(new RTCSessionDescriptionInit
            {
                type = RTCSdpType.answer,
                sdp = answer.GetProperty("payload").GetProperty("sdp").GetString(),
            }));
            await open.Task.WaitAsync(Timeout);
            channel.send("""{"type":"update","version":"1.0.8"}""");
            await Task.Delay(TimeSpan.FromSeconds(1));
            Assert.Equal(0, started);

            // What another agent or a panel socket gets relayed carries its peerId.
            await connection.SendAsync("""{"type":"update","version":"1.0.8","peerId":"other-node"}""");
            await connection.SendAsync("""{"type":"update","version":"1.0.9"}""");
            var status = await connection.ReceiveAsync("update-status");

            Assert.Equal(("started", "1.0.9"), (status.GetProperty("state").GetString(), status.GetProperty("version").GetString()));
            Assert.Equal(1, started);
            Assert.True(File.Exists(Path.Combine(dir, "guncelleme", "saglik.json")));
        }
        finally
        {
            await client.DisposeAsync();
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task AWakeTheServerAsksFor_IsSent_AndTheServerKnowsWhereThisComputerIs()
    {
        var wake = new FakeWakeOnLan();
        using var server = new SignalingServer();
        var client = CreateClient();
        client.AttachWakeOnLan(wake);
        try
        {
            var accepted = server.AcceptAsync();
            Assert.True(await client.ConnectAsync("test-node", server.Url).WaitAsync(Timeout));
            using var connection = await accepted;
            var info = await connection.ReceiveAsync("network-info");
            Assert.Equal(
                """[{"mac":"02:00:00:00:00:10","subnet":"192.168.1.0/24","gateway":"02:00:00:00:00:01","wired":true,"wake":false}]""",
                info.GetProperty("networks").GetRawText());

            // What another agent or a panel socket gets relayed carries its peerId.
            await connection.SendAsync("""{"type":"wake","peerId":"other-node","payload":{"id":"1","macs":["aa:bb:cc:dd:ee:00"]}}""");
            await connection.SendAsync("""{"type":"wake","payload":{"id":"2","macs":["aa:bb:cc:dd:ee:ff"]}}""");
            var result = await connection.ReceiveAsync("wake-result");
            Assert.Equal(("2", ""), (result.GetProperty("id").GetString(), result.GetProperty("error").GetString()));
            Assert.Equal(new[] { "aa:bb:cc:dd:ee:ff" }, wake.Woken);

            wake.Problem = new InvalidOperationException("no network");
            await connection.SendAsync("""{"type":"wake","payload":{"id":"3","macs":["aa:bb:cc:dd:ee:ff"]}}""");
            result = await connection.ReceiveAsync("wake-result");
            Assert.Equal(("3", "no network"), (result.GetProperty("id").GetString(), result.GetProperty("error").GetString()));
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task ThePanelRecords_AndIsToldHowThatGoes()
    {
        var recorder = new FakeRecorder();
        using var server = new SignalingServer();
        var client = CreateClient(recorder: recorder);
        try
        {
            var accepted = server.AcceptAsync();
            Assert.True(await client.ConnectAsync("test-node", server.Url).WaitAsync(Timeout));
            using var connection = await accepted;
            using var panel = CreatePanel();
            var (input, told) = await ConnectAsync(connection, panel);

            // Both sides open an "input" channel and each is told, so a state may come twice.
            using var cts = new CancellationTokenSource(Timeout);
            async Task ToldAsync(string expected)
            {
                var message = Encoding.UTF8.GetBytes(expected).Prepend((byte)DataChannelMessageType.RecordingState).ToArray();
                while (!message.SequenceEqual(await told.ReadAsync(cts.Token)))
                {
                }
            }

            await ToldAsync("""{"number":0,"on":false,"running":false,"elapsedMs":0,"end":null,"saved":null}""");
            input.send(new byte[] { (byte)DataChannelMessageType.RecordingControl, 1 });
            await ToldAsync("""{"number":1,"on":true,"running":true,"elapsedMs":1500,"end":null,"saved":null}""");
            input.send(new byte[] { (byte)DataChannelMessageType.RecordingControl, 0 });
            await ToldAsync("""{"number":1,"on":false,"running":false,"elapsedMs":2500,"end":"stopped","saved":"20261225-100000"}""");
        }
        finally
        {
            await client.DisposeAsync();
        }
    }

    private sealed class FakeRecorder : ISessionRecorder
    {
        public RecordingState State { get; private set; } = new(0, false, false, 0);
        public event Action? StateChanged;

        public void Start() => Change(new RecordingState(1, true, true, 1500));
        public void Stop() => Change(new RecordingState(1, false, false, 2500, RecordingEnd.Stopped, "20261225-100000"));
        public void AddFrame(string codec, byte[] frame, uint elapsed) { }

        private void Change(RecordingState state)
        {
            State = state;
            StateChanged?.Invoke();
        }
    }

    /// <summary>
    /// Connects the panel to the agent. Returns its "input" channel, open, and everything the
    /// agent tells on that channel and on its own one.
    /// </summary>
    private static async Task<(RTCDataChannel Input, ChannelReader<byte[]> Told)> ConnectAsync(PanelSide connection, RTCPeerConnection panel)
    {
        var told = Channel.CreateUnbounded<byte[]>();
        void Listen(RTCDataChannel channel)
        {
            if (channel.label == "input") channel.onmessage += (_, _, data) => told.Writer.TryWrite(data);
        }
        panel.ondatachannel += Listen;
        var input = await panel.createDataChannel("input");
        var opened = new TaskCompletionSource();
        input.onopen += () => opened.TrySetResult();
        Listen(input);

        var offer = panel.createOffer();
        await panel.setLocalDescription(offer);
        await connection.SendAsync(JsonSerializer.Serialize(new { type = "offer", peerId = "user:a:1", payload = new { type = "offer", offer.sdp } }));
        var answer = await connection.ReceiveAsync("answer");
        Assert.Equal(SetDescriptionResultEnum.OK, panel.setRemoteDescription(new RTCSessionDescriptionInit
        {
            type = RTCSdpType.answer,
            sdp = answer.GetProperty("payload").GetProperty("sdp").GetString(),
        }));
        await opened.Task.WaitAsync(Timeout);
        return (input, told.Reader);
    }

    private sealed class FakeWakeOnLan : IWakeOnLanService
    {
        public List<string> Woken { get; } = new();
        public Exception? Problem { get; set; }

        public IReadOnlyList<LocalNetwork> Networks() =>
            new[] { new LocalNetwork("02:00:00:00:00:10", "192.168.1.0/24", "02:00:00:00:00:01", true, false) };

        public Task WakeAsync(IReadOnlyCollection<string> macAddresses)
        {
            if (Problem != null) throw Problem;
            Woken.AddRange(macAddresses);
            return Task.CompletedTask;
        }
    }

    /// <summary>A connection that offers what the panel does: video first, then audio.</summary>
    private static RTCPeerConnection CreatePanel()
    {
        var panel = PeerConnections.Create(null);
        panel.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, 96), MediaStreamStatusEnum.RecvOnly));
        panel.addTrack(new MediaStreamTrack(new AudioFormat(AudioCodecsEnum.OPUS, 111, 48000, 2), MediaStreamStatusEnum.RecvOnly));
        return panel;
    }

    /// <summary>
    /// Sends the panel's offer and waits for the agent's answer. Its first media section must
    /// have the agent's addresses: a browser reads them from no other.
    /// </summary>
    private static async Task OfferAsync(PanelSide connection, string peerId, RTCPeerConnection panel)
    {
        var offer = new { type = "offer", sdp = panel.createOffer().sdp };
        await connection.SendAsync(JsonSerializer.Serialize(new { type = "offer", peerId, payload = offer }));
        var answer = await connection.ReceiveAsync("answer");
        var firstSection = answer.GetProperty("payload").GetProperty("sdp").GetString()!.Split("m=")[1];
        Assert.Contains("a=candidate:", firstSection);
    }

    private WebRtcClient CreateClient(ILogger<WebRtcClient>? logger = null, ICapturer? capturer = null, Func<bool>? inRemoteDesktop = null, IInputInjection? input = null, ISessionRecorder? recorder = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var agent = new AgentConfig
        {
            NodeId = "test-node",
            ControlPlaneUrl = "http://control-plane.test",
            PrivateKey = Convert.ToBase64String(key.ExportECPrivateKey()),
        };
        var auth = new ControlPlaneAuthClient(agent, new HttpClient(new TokenIssuer()), NullLogger.Instance);

        return new WebRtcClient(
            logger ?? new OutputLogger(_output),
            Options.Create(new NetworkConfig { StunServers = string.Empty }),
            capturer ?? new FakeCapturer(),
            input ?? DispatchProxy.Create<IInputInjection, NoInput>(),
            new HttpClient(),
            authClient: auth,
            sessionRecorder: recorder,
            inRemoteDesktop: inRemoteDesktop);
    }

    /// <summary>
    /// GEÇİCİ: 28 Aralık 2026 hatasını Windows'ta arar. UZEK_TEKRAR_DK dakika boyunca teklif
    /// yollar; cevap gelmezse ajanın ve SIPSorcery'nin kaydıyla düşer. Değişken yoksa bir şey yapmaz.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tekrar_HerTeklifCevapAlir(bool connect)
    {
        if (!double.TryParse(Environment.GetEnvironmentVariable("UZEK_TEKRAR_DK"), out var minutes)) return;
        SIPSorcery.LogFactory.Set(TraceLog.Instance);
        TraceLog.Refusals = 0;
        var total = Stopwatch.StartNew();
        int offers = 0, problems = 0;
        long slowest = 0;
        while (total.Elapsed.TotalMinutes < minutes)
        {
            TraceLog.Lines.Clear();
            var offer = Stopwatch.StartNew();
            using var server = new SignalingServer();
            var client = CreateClient(TraceLog.Instance);
            try
            {
                var accepted = server.AcceptAsync();
                Assert.True(await client.ConnectAsync("test-node", server.Url).WaitAsync(Timeout));
                using var connection = await accepted;
                await connection.ReceiveAsync("join");
                for (var i = 0; i < 3; i++)
                {
                    using var panel = CreatePanel();
                    offer.Restart();
                    if (connect) await ConnectAsync(connection, panel);
                    else await OfferAsync(connection, "user:a:" + i, panel);
                    offers++;
                    slowest = Math.Max(slowest, offer.ElapsedMilliseconds);
                }
            }
            catch (Exception ex)
            {
                problems++;
                _output.WriteLine($"=== {offers}. teklif, {offer.ElapsedMilliseconds} ms: {ex}");
                foreach (var line in TraceLog.Lines) _output.WriteLine(line);
                if (problems >= 3) break;
            }
            finally
            {
                await client.DisposeAsync();
            }
        }
        _output.WriteLine($"{offers} teklif, {problems} sorun, {TraceLog.Refusals} port reddi, en yavaş {slowest} ms");
        Assert.Equal(0, problems);
    }

    private sealed class TraceLog : ILoggerFactory, ILogger<WebRtcClient>
    {
        public static readonly TraceLog Instance = new();
        public static readonly System.Collections.Concurrent.ConcurrentQueue<string> Lines = new();
        public static int Refusals;
        public ILogger CreateLogger(string categoryName) => this;
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is SocketException { SocketErrorCode: SocketError.NoBufferSpaceAvailable }) Interlocked.Increment(ref Refusals);
            if (IsEnabled(logLevel)) Lines.Enqueue($"{DateTime.UtcNow:HH:mm:ss.fff} t{Environment.CurrentManagedThreadId} {logLevel}: {formatter(state, exception)} {exception}");
        }
    }

    /// <summary>
    /// The agent's log, shown with a test that fails. On 28 Dec 2026 the agent did not answer an
    /// offer in time on the build server, and nothing told why: HandleOffer logs what goes wrong
    /// and the tests threw the log away.
    /// </summary>
    private sealed class OutputLogger : ILogger<WebRtcClient>
    {
        private readonly ITestOutputHelper _output;
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public OutputLogger(ITestOutputHelper output) => _output = output;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            try
            {
                _output.WriteLine($"{_clock.ElapsedMilliseconds,6} ms {logLevel}: {formatter(state, exception)}{(exception == null ? "" : Environment.NewLine + exception)}");
            }
            catch (InvalidOperationException)
            {
                // The test is over; a loop of its agent is still ending.
            }
        }
    }

    /// <summary>Counts the peer connections the agent closes.</summary>
    private sealed class RecordingLogger : ILogger<WebRtcClient>
    {
        private int _connectionsClosed;

        public int ConnectionsClosed => Volatile.Read(ref _connectionsClosed);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception) == "WebRTC connection state: closed") Interlocked.Increment(ref _connectionsClosed);
        }
    }

    /// <summary>A WebSocket server on loopback that accepts the agent like /api/v1/ws does.</summary>
    private sealed class SignalingServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public SignalingServer() => _listener.Start();

        public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";

        public async Task<PanelSide> AcceptAsync()
        {
            using var cts = new CancellationTokenSource(Timeout);
            var tcp = await _listener.AcceptTcpClientAsync(cts.Token);
            var stream = tcp.GetStream();

            var request = await ReadRequestHeadAsync(stream, cts.Token);
            var lines = request.Split("\r\n");
            Assert.StartsWith("GET /api/v1/ws?token=", lines[0]);
            var key = lines
                .Select(line => line.Split(':', 2))
                .Single(parts => parts.Length == 2 && parts[0].Trim().Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))[1]
                .Trim();
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                           $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), cts.Token);

            var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });
            return new PanelSide(tcp, socket);
        }

        private static async Task<string> ReadRequestHeadAsync(Stream stream, CancellationToken cancellationToken)
        {
            var head = new List<byte>();
            var one = new byte[1];
            while (head.Count < 4 || head[^4] != '\r' || head[^3] != '\n' || head[^2] != '\r' || head[^1] != '\n')
            {
                if (await stream.ReadAsync(one, cancellationToken) == 0)
                {
                    throw new IOException("connection closed during the handshake");
                }
                head.Add(one[0]);
            }
            return Encoding.ASCII.GetString(head.ToArray());
        }

        public void Dispose() => _listener.Stop();
    }

    /// <summary>The control plane's end of one agent socket.</summary>
    private sealed class PanelSide : IDisposable
    {
        private readonly TcpClient _tcp;
        private readonly WebSocket _socket;

        public PanelSide(TcpClient tcp, WebSocket socket)
        {
            _tcp = tcp;
            _socket = socket;
        }

        public async Task SendAsync(string json)
        {
            using var cts = new CancellationTokenSource(Timeout);
            await _socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, cts.Token);
        }

        /// <summary>The next message of this type, skipping others (keep-alive pings).</summary>
        public async Task<JsonElement> ReceiveAsync(string type)
        {
            using var cts = new CancellationTokenSource(Timeout);
            var buffer = new byte[4096];
            using var message = new MemoryStream();
            while (true)
            {
                var result = await _socket.ReceiveAsync(buffer, cts.Token);
                Assert.NotEqual(WebSocketMessageType.Close, result.MessageType);
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                {
                    continue;
                }

                using var document = JsonDocument.Parse(message.ToArray());
                message.SetLength(0);
                if (document.RootElement.GetProperty("type").GetString() == type)
                {
                    return document.RootElement.Clone();
                }
            }
        }

        /// <summary>A close frame, as on a server shutdown.</summary>
        public async Task CloseAsync()
        {
            using var cts = new CancellationTokenSource(Timeout);
            await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "idle timeout", cts.Token);
        }

        /// <summary>The connection just ends, as on a read timeout.</summary>
        public void Drop()
        {
            // Reset rather than close: the agent gets no close frame and no orderly FIN.
            _tcp.Client.LingerState = new LingerOption(true, 0);
            _socket.Abort();
            _tcp.Dispose();
        }

        public void Dispose()
        {
            _socket.Dispose();
            _tcp.Dispose();
        }
    }

    /// <summary>Answers /api/v1/register with a token, like the Go control plane.</summary>
    private sealed class TokenIssuer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');

            var exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
            var body = JsonSerializer.Serialize(new
            {
                node_id = "test-node",
                access_token = $"{B64("{\"alg\":\"none\"}")}.{B64("{\"exp\":" + exp + "}")}.test",
                refresh_token = "refresh-1",
                expires_in = 3600,
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    /// <summary>Captures nothing but the frames a test raises.</summary>
    private sealed class FakeCapturer : ICapturer
    {
        public event Action<CapturedFrame>? FrameCaptured;
        public bool IsCapturing => false;
        public bool Watched { get; set; }
        public bool PointerDrawnByViewer { get; set; }
        public IReadOnlyList<DisplayInfo> AvailableDisplays { get; init; } = Array.Empty<DisplayInfo>();
        private readonly Channel<string> _chosen = Channel.CreateUnbounded<string>();
        private volatile string? _display;
        public ChannelReader<string> Chosen => _chosen.Reader;
        public void SelectDisplay(string id)
        {
            _display = id;
            _chosen.Writer.TryWrite(id);
        }
        private DisplayInfo Display => AvailableDisplays.FirstOrDefault(d => d.Id == _display, AvailableDisplays.FirstOrDefault());
        public void Raise(bool placeholder) => FrameCaptured?.Invoke(new CapturedFrame
        {
            Width = 64,
            Height = 48,
            MonitorId = Display.Id,
            DesktopLeft = Display.Bounds.X,
            DesktopTop = Display.Bounds.Y,
            PixelData = new byte[64 * 48 * 4],
            Timestamp = DateTime.UtcNow,
            IsPlaceholder = placeholder,
        });
        public Task<bool> StartAsync(IntPtr windowHandle = default, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task StopAsync() => Task.CompletedTask;
        public void Dispose() { }
    }

    /// <summary>An input injector that is never called in these tests.</summary>
    public class NoInput : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
    }

    /// <summary>An input injector that notes where the mouse is sent.</summary>
    public class RecordingInput : DispatchProxy
    {
        private readonly Channel<(int X, int Y)> _moves = Channel.CreateUnbounded<(int, int)>();
        public ChannelReader<(int X, int Y)> Moves => _moves.Reader;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IInputInjection.InjectMouseMove)) _moves.Writer.TryWrite(((int)args![0]!, (int)args[1]!));
            return null;
        }
    }
}
