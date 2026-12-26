using BeatBridge;
using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

class Checks
{
    static void Expect(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("OK " + name);
    }
    [STAThread]
    static void Main()
    {
        var now = DateTimeOffset.UtcNow;
        var guard = new ConnectionGuard(() => now);
        const string ip = "192.0.2.1";
        for (int i = 0; i < 12; i++) if (guard.RetrySeconds(ip) != 0) throw new Exception();
        Expect(guard.RetrySeconds(ip) == 60 && guard.RetrySeconds("192.0.2.2") == 0, "per-IP attempt rate");
        now = now.AddMinutes(1);
        for (int i = 0; i < 5; i++) guard.Invalid(ip);
        Expect(guard.RetrySeconds(ip) == 900, "15 minute ban");
        var snapshot = guard.Snapshot();
        guard.Clear();
        Expect(guard.Blocked(ip) && guard.Snapshot().Events.Length == 0, "history independent of bans");
        guard.Lift(ip);
        Expect(!guard.Blocked(ip), "manual unblock");
        guard.Restore(snapshot);
        now = now.AddMinutes(15);
        Expect(guard.RetrySeconds(ip) == 0, "automatic ban expiry");
        for (int i = 0; i < 205; i++) guard.Invalid(ConnectionGuard.Shared);
        Expect(guard.Snapshot().Events.Length == 200 && !guard.Blocked(ConnectionGuard.Shared), "bounded log and proxy isolation");
        var loop = System.Net.IPAddress.Loopback;
        Expect(ConnectionGuard.Identify(1, loop, ip, ip, true) == "127.0.0.1" &&
            ConnectionGuard.Identify(2, loop, null, ip, false) == ConnectionGuard.Shared &&
            ConnectionGuard.Identify(2, loop, null, ip, true) == ip &&
            ConnectionGuard.Identify(0, loop, ip, null, false) == ip, "trusted header boundaries");
        var slot = new InviteSlot();
        var invitation = Invitation.Parse(slot.Issue("wss://music.example/beat", false));
        var secret = slot.Current()!;
        Expect(invitation.Send && Convert.ToHexString(secret) == invitation.Secret && slot.First(secret) && slot.Bind(secret, "a") && !slot.Eligible(secret, "b"), "invite direction and device binding");
        slot.Issue(invitation.Address, true);
        Expect(!slot.Eligible(secret, "a"), "link rotation");
        var mix = new MixxxClock();
        long sec = System.Diagnostics.Stopwatch.Frequency;
        void Tick(long time, int bpm)
        {
            mix.Message(0x90 | (50 << 8) | (100 << 16), time);
            mix.Message(0x90 | (52 << 8) | ((bpm - 50) << 16), time);
            mix.Message(0x90 | (50 << 8), time + 1);
        }
        Tick(sec, 120);
        Expect(mix.At(sec + sec / 4, 0) == (120d, 0.5), "Mixxx 120 BPM half beat");
        Tick(sec + sec / 2, 150);
        var moved = mix.At(sec * 17 / 10, 0);
        Expect(moved.Bpm == 150 && Math.Abs(moved.Beat - 1.5) < .001, "tempo change and phase correction");
        mix.NextBar();
        Tick(sec * 19 / 10, 150);
        Expect(mix.At(sec * 19 / 10, 0).Beat == 0 && mix.At(sec * 4, 0).Bpm == 0, "downbeat reset and stale source");
        var analyzer = new Analyzer();
        var bands = new double[Analyzer.Bands];
        for (int block = 0; block < 10; block++)
        {
            var audio = new byte[Codec.Bytes];
            for (int i = 0; i < 240; i++) BitConverter.TryWriteBytes(audio.AsSpan(8 * i), (float)Math.Sin(Math.Tau * (block * 240 + i) / 48));
            analyzer.Push(audio);
        }
        var levels = analyzer.Snapshot(bands);
        Expect(levels.L > .99 && levels.R == 0 && bands.Max() > .9 && Array.IndexOf(bands, bands.Max()) is 26 or 27, "1 kHz spectrum and stereo separation");
        var prefs = new Preferences { Role = 1, Join = "lan.example", Output = "out" };
        var window = new ConsoleView(prefs);
        Expect(((TempoProfile)window.Timing.SelectedItem).Name == "Resolume", "default VJ output");
        window.Direction.SelectedIndex = 0;
        Expect(((TempoProfile)window.Timing.SelectedItem).Name == "djay Pro", "default DJ source");
        foreach (var p in TempoProfile.Choices(true).Where(p => p.Single))
        {
            if (p.SourceTempo(0, 125) != 0 || p.SourceTempo(1, 125) != 125 || p.SourceTempo(2, 125) != 0)
                throw new Exception("single-peer gating failed");
        }
        Expect(TempoProfile.Choices(true).Single(p => p.Name == "Shared Link session").SourceTempo(3, 121) == 121 &&
            TempoProfile.Choices(true).Last().SourceTempo(1, 121) == 0, "shared and disabled routing");
        using (var listener = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
        {
            var remote = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
            listener.Client.ReceiveTimeout = 2500;
            using var osc = new TempoOutput(((System.Net.IPEndPoint)listener.Client.LocalEndPoint!).Port);
            foreach (float speed in new[] { 123.5f, 149f })
            {
                osc.Update(speed);
                var packet = listener.Receive(ref remote);
                Expect(System.Text.Encoding.ASCII.GetString(packet[..^4]) == "/composition/tempocontroller/tempo\0\0,f\0\0" &&
                    System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(packet.AsSpan(packet.Length - 4)) == speed, "OSC " + speed);
            }
        }
        prefs.SourceProfile = "Serato DJ Pro"; prefs.DestinationProfile = "Display only";
        Expect(Session.Endpoint("10.0.0.2", 9000).Port == 9000 &&
            Session.Endpoint("198.51.100.3", 7000).AbsolutePath == "/beat" &&
            Session.Endpoint("wss://music.example", 7000).Port == 443, "Windows views and endpoints");
        var path = Path.GetTempFileName();
        try
        {
            prefs.Trusted["test"] = DateTimeOffset.UtcNow.AddHours(24);
            prefs.Save(path);
            var stored = Preferences.Load(path);
            Expect(stored.SourceProfile == "Serato DJ Pro" && stored.DestinationProfile == "Display only", "stored profiles");
            Expect(stored.Output == "out" && stored.Join == prefs.Join && stored.MyId() == prefs.MyId() && stored.Allowed("test"), "saved settings and approval");
            stored.Trusted["test"] = DateTimeOffset.UtcNow.AddSeconds(-2);
            Expect(!stored.Allowed("test"), "approval expiry");
        }
        finally { File.Delete(path); }
        var generator = new LineCheck();
        generator.Start();
        var bytes = new byte[Codec.Bytes];
        generator.Apply(bytes);
        var samples = MemoryMarshal.Cast<byte, float>(bytes.AsSpan()).ToArray();
        Expect(samples.Max() > 0.02 && samples.Max() <= .081 && samples.Chunk(2).All(s => s[0] == s[1]), "independent stereo test signal");
        for (int i = 1; i < 80; i++) generator.Apply(bytes);
        var silence = new byte[Codec.Bytes];
        generator.Apply(silence);
        Expect(silence.All(v => v == 0), "tone finishes");
        using var native = new Clock(false);
        native.Set(0, 143, 1.75);
        native.Read(0, out double rate, out double beat);
        Expect(Math.Abs(rate - 143) < 0.001 && Math.Abs(Math.IEEERemainder(beat - 1.75, 4)) < 0.1, "isolated Link clock");
        foreach (bool small in new[] { false, true })
        {
            using var tx = new Codec(prefs.Key, small);
            using var rx = new Codec(prefs.Key);
            var f = new Frame(400, 143, beat, bytes, "Interface");
            var wire = tx.Seal(f);
            var decoded = rx.Open(wire);
            Expect(decoded.Bpm == rate && decoded.Beat == beat && (small ? decoded.Audio.Any(v => v != 0) : decoded.Audio.SequenceEqual(bytes)), "audio and timing " + (small ? "Opus" : "PCM"));
            wire[^1] ^= 32;
            try { rx.Open(wire); throw new Exception("corrupted packet accepted"); } catch (CryptographicException) { }
        }
        var timings = new List<int>();
        var queue = new Playout(15, (_, offset) => timings.Add(offset));
        for (int i = 0; i < 3; i++) queue.Push(new Frame(i, 120, 0, silence, "test"));
        queue.Read(new byte[8000], 0, 8000);
        Expect(timings.SequenceEqual(new[] { 0, 5000, 10000 }) && queue.Gaps == 1, "sample timing and buffer exhaustion");
        Smoke(false).GetAwaiter().GetResult();
        Smoke(true).GetAwaiter().GetResult();
    }
    class Synthetic(Options config, Preferences preferences, Action<string> onReady, Func<string, string, CancellationToken, Task<bool>> decide)
        : Session(config, onReady, preferences, decide)
    {
        public int Finished;
        protected override async Task Send(WebSocket ws, byte[] k, CancellationToken t)
        {
            using var c = new Codec(k);
            for (int i = 0; i < 5; i++)
            {
                var sound = new Frame(i, 110 + i, 2 + i * .01, new byte[Codec.Bytes], i == 0 ? "First" : "Changed");
                await ws.SendAsync(c.Seal(sound), WebSocketMessageType.Binary, true, t);
            }
            await Receive(ws, t);
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "simulated loss", t);
        }
        protected override async Task Play(WebSocket ws, byte[] k, CancellationToken t, Action ready)
        {
            using var c = new Codec(k);
            for (int i = 0; i < 5; i++)
            {
                var received = c.Open(await Receive(ws, t));
                if (received.Bpm != 110 + i || received.Source != (i == 0 ? "First" : "Changed")) throw new Exception("incorrect metadata");
            }
            ready();
            Interlocked.Increment(ref Finished);
            await ws.SendAsync(new byte[] { 1 }, WebSocketMessageType.Binary, true, t);
            await Receive(ws, t);
        }
    }
    static async Task Smoke(bool vjHost)
    {
        using var timeout = new CancellationTokenSource(18000);
        var token = timeout.Token;
        var dj = new Preferences();
        var vj = new Preferences();
        int requests = 0;
        var o = new Options("", false, false, 60, 0, 2, 48387, "127.0.0.1", "");
        var address = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new Synthetic(o, dj, address.SetResult, (fingerprint, _, _) =>
        {
            if (dj.Allowed(fingerprint)) return Task.FromResult(true);
            requests++;
            bool match = fingerprint == vj.MyId();
            if (match) dj.Trusted[fingerprint] = DateTimeOffset.UtcNow.AddHours(24);
            return Task.FromResult(match);
        })
        { Transmit = !vjHost };
        var listening = host.Host(token);
        var parts = (await address.Task.WaitAsync(token)).Split('#');
        var endpoint = o with { Address = parts[0], Secret = parts[1] };
        Synthetic Receiver(Preferences p) => new(endpoint, p, _ => { }, (_, _, _) => Task.FromResult(false)) { Transmit = vjHost };
        var stranger = Receiver(new Preferences());
        try { await stranger.Join(token); } catch (InvalidOperationException ex) when (ex.Message.Contains("declined")) { }
        Expect(stranger.Finished == 0, "declined peer");
        if (vjHost)
        {
            var custom = Invitation.Parse(host.Invitations.Issue(parts[0], false));
            endpoint = endpoint with { Secret = "i:" + custom.Secret };
        }
        var peer = Receiver(vj);
        var stream = peer.Join(token);
        while ((vjHost ? host : peer).Finished < 2)
        {
            if (stream.IsCompleted) await stream;
            await Task.Delay(30, token);
        }
        Expect(requests == 2, (vjHost ? "VJ host" : "DJ host") + " · device change, live BPM, dropped socket and trusted reconnection");
        if (vjHost)
        {
            var log = dj.Access.Snapshot().Events;
            Console.WriteLine(string.Join(", ", log.Select(e => e.Event)));
            Expect(log.Count(e => e.Event == "Approved") == 2, "invited streaming and approved reconnect");
        }
        timeout.Cancel();
        try { await Task.WhenAll(listening, stream); } catch (OperationCanceledException) { }
    }
}
