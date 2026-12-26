using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Runtime.InteropServices;

namespace BeatBridge;

record Route(string Key, bool Monitor, string Label)
{
    public override string ToString() => Label;
    public static IEnumerable<Route> Available(bool dj)
    {
        using var mm = new MMDeviceEnumerator();
        var endpoints = mm.EnumerateAudioEndPoints(dj ? DataFlow.All : DataFlow.Render, DeviceState.Active);
        foreach (var endpoint in endpoints)
        {
            using (endpoint)
            {
                bool playback = dj && endpoint.DataFlow == DataFlow.Render;
                var prefix = !dj ? "" : playback ? "Loopback  /  " : "Input  /  ";
                yield return new Route(endpoint.ID, playback, prefix + endpoint.FriendlyName);
            }
        }
    }
}

sealed class PatchBay : IDisposable
{
    readonly MMDeviceEnumerator mm = new();
    MMDevice? endpoint;
    Input? capture;
    WasapiOut? speaker;
    public Route? Current { get; private set; }
    public readonly BufferedWaveProvider Samples = new(Codec.Format)
    { BufferDuration = TimeSpan.FromMilliseconds(150), DiscardOnBufferOverflow = true };
    public volatile Exception? Failure;

    public void RouteTo(Route next, IWaveProvider? stream)
    {
        if (Current == next) return;
        Release();
        Samples.ClearBuffer();
        endpoint = mm.GetDevice(next.Key);
        if (stream == null)
        {
            capture = new Input(endpoint, next.Monitor) { WaveFormat = Codec.Format };
            capture.DataAvailable += (_, chunk) => Samples.AddSamples(chunk.Buffer, 0, chunk.BytesRecorded);
            capture.RecordingStopped += (_, end) => { if (end.Exception != null) Failure = end.Exception; };
            capture.StartRecording();
        }
        else
        {
            speaker = new WasapiOut(endpoint, AudioClientShareMode.Shared, true, 20);
            speaker.Init(stream);
            speaker.PlaybackStopped += (_, end) => { if (end.Exception != null) Failure = end.Exception; };
            speaker.Play();
        }
        Current = next;
    }
    void Release()
    {
        capture?.Dispose();
        speaker?.Stop();
        speaker?.Dispose();
        endpoint?.Dispose();
        capture = null;
        speaker = null;
        endpoint = null;
    }
    public void Dispose() { Release(); mm.Dispose(); }
}

class LineCheck
{
    int remaining;
    public void Start() => Interlocked.Exchange(ref remaining, 80);
    public void Apply(byte[] pcm)
    {
        if (Volatile.Read(ref remaining) <= 0) return;
        int index = 79 - Interlocked.Decrement(ref remaining);
        var stereo = MemoryMarshal.Cast<byte, float>(pcm.AsSpan());
        for (int channel = 0; channel < stereo.Length; channel += 2)
        {
            int sample = index * Codec.Samples + channel / 2;
            double envelope = Math.Clamp(Math.Min(sample, 19199 - sample) / 360.0, 0, 1);
            float value = (float)(Math.Sin(Math.Tau * 660 * sample / 48000) * 0.08 * envelope);
            stereo[channel] = stereo[channel + 1] = value;
        }
    }
}

partial class Session
{
    public volatile Route? Routing;
    public volatile string Origin = "";
    public volatile bool OnAir;
    public readonly LineCheck Check = new();
    public TempoProfile Timing { get; init; } = TempoProfile.Choices(false)[0];
    public int OscPort { get; init; } = 7000;
    public string MidiPort { get; init; } = "";
    public readonly Analyzer Analyzer = new();
    public volatile MixxxClock? Grid;

    protected virtual async Task Send(WebSocket socket, byte[] secret, CancellationToken lifetime)
    {
        using var signal = new Codec(secret, o.Compact);
        using var mixxx = Timing.Kind == TempoKind.Mixxx ? new MixxxInput(MidiPort) : null;
        Grid = mixxx?.Clock;
        using var timeline = Timing.Kind == TempoKind.Link ? new Clock() : null;
        using var bay = new PatchBay();
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        Task incoming = Receive(socket, ending.Token);
        long number = 0;
        var pacing = Stopwatch.StartNew();
        long deadline = 0;
        try
        {
            while (!incoming.IsCompleted)
            {
                var route = Routing ?? throw new InvalidOperationException("Select an input.");
                bay.RouteTo(route, null);
                if (bay.Failure != null) throw bay.Failure;
                OnAir = true;
                Status = "Sending to approved receiver";
                Origin = route.Label;
                long now = pacing.ElapsedMilliseconds;
                // Avoid replaying stale music after a blocked socket.
                if (now - deadline > 65)
                {
                    deadline = now;
                    bay.Samples.ClearBuffer();
                }
                if (now < deadline)
                {
                    await Task.Delay((int)(deadline - now), lifetime);
                    continue;
                }
                // WASAPI delivers batches. Keep one capture period in reserve.
                if (number == 0 && now < 20)
                {
                    await Task.Delay(20, lifetime);
                    deadline = pacing.ElapsedMilliseconds;
                }
                var pcm = new byte[Codec.Bytes];
                var pending = bay.Samples.BufferedBytes;
                if (pending > Codec.Bytes * 12)
                {
                    while (bay.Samples.BufferedBytes > Codec.Bytes * 5)
                        bay.Samples.Read(pcm, 0, pcm.Length);
                    pending = bay.Samples.BufferedBytes;
                }
                bay.Samples.Read(pcm, 0, pcm.Length);
                Check.Apply(pcm);
                int shift = -(int)(pending * 1000000L / 384000);
                double speed = 0, phase = 0;
                int peers = timeline?.Read(shift, out speed, out phase) ?? 0;
                speed = Timing.SourceTempo(peers, speed);
                if (mixxx != null) (speed, phase) = mixxx.Clock.At(Stopwatch.GetTimestamp(), shift);
                var block = new Frame(++number, speed, phase, pcm, route.Label);
                Meter(block, peers, o.Compact ? "Opus · 320 kbps" : "Float PCM · 48 kHz");
                await socket.SendAsync(signal.Seal(block), WebSocketMessageType.Binary, true, lifetime);
                deadline += 5;
            }
            await incoming;
        }
        finally
        {
            ending.Cancel();
            OnAir = false;
            Origin = "";
            try { await incoming; } catch (Exception) when (ending.IsCancellationRequested) { }
        }
    }

    protected virtual async Task Play(WebSocket socket, byte[] secret, CancellationToken lifetime, Action ready)
    {
        using var signal = new Codec(secret);
        using var timeline = Timing.Kind == TempoKind.Link ? new Clock() : null;
        using var osc = Timing.Kind == TempoKind.Osc ? new TempoOutput(OscPort) : null;
        using var bay = new PatchBay();
        long previous = -1;
        void Sync(Frame block, int lead)
        {
            int adjustment = (o.Trim + 10) * 1000 + lead;
            if (block.Bpm > 0) timeline?.Set(adjustment, block.Bpm, block.Beat);
            osc?.Update(block.Bpm);
            int peers = timeline?.Read(0, out _, out _) ?? 0;
            Meter(block, peers, osc?.Failed == true ? "OSC send failed" : $"{o.Buffer} ms target");
        }
        var buffer = new Playout(o.Buffer, Sync);
        try
        {
            for (; ; )
            {
                var block = signal.Open(await Receive(socket, lifetime));
                if (block.Id <= previous) throw new System.IO.IOException("Out of sequence");
                var route = Routing ?? throw new InvalidOperationException("Select an output.");
                bay.RouteTo(route, buffer);
                if (bay.Failure != null) throw bay.Failure;
                if (previous < 0) ready();
                previous = block.Id;
                Origin = block.Source;
                buffer.Push(block);
                if (previous % 20 == 1)
                    Status = $"Receiving   ·   {buffer.Queued} ms queued   ·   {buffer.Gaps} gaps   ·   {buffer.Drops} dropped";
            }
        }
        finally { Origin = ""; }
    }
}
