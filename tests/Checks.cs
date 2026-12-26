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
        var prefs = new Preferences { Role = 1, Join = "lan.example", Output = "out" };
        _ = new ConsoleView(prefs);
        _ = new ConsoleView(new Preferences());
        Expect(Session.Endpoint("10.0.0.2", 9000).Port == 9000 &&
            Session.Endpoint("198.51.100.3", 7000).AbsolutePath == "/beat" &&
            Session.Endpoint("wss://music.example", 7000).Port == 443, "Windows views and endpoints");
        var path = Path.GetTempFileName();
        try
        {
            prefs.Trusted["test"] = DateTimeOffset.UtcNow.AddHours(24);
            prefs.Save(path);
            var stored = Preferences.Load(path);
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
        var peer = Receiver(vj);
        var stream = peer.Join(token);
        while ((vjHost ? host : peer).Finished < 2)
        {
            if (stream.IsCompleted) await stream;
            await Task.Delay(30, token);
        }
        Expect(requests == 2, (vjHost ? "VJ host" : "DJ host") + " · device change, live BPM, dropped socket and trusted reconnection");
        timeout.Cancel();
        try { await Task.WhenAll(listening, stream); } catch (OperationCanceledException) { }
    }
}
