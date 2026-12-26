using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Concentus;
using Concentus.Enums;
namespace BeatBridge;

class Clock : IDisposable
{
    [DllImport("BeatClock")] static extern IntPtr startClock(int network);
    [DllImport("BeatClock")] static extern void stopClock(IntPtr p);
    [DllImport("BeatClock")] static extern int snapshot(IntPtr p, int us, out double tempo, out double beat);
    [DllImport("BeatClock")] static extern void follow(IntPtr p, int us, double tempo, double beat);
    IntPtr p;
    public Clock(bool network = true) { p = startClock(network ? 1 : 0); if (p == 0) throw new Exception("Ableton Link could not start."); }
    public int Read(int us, out double tempo, out double beat) => snapshot(p, us, out tempo, out beat);
    public void Set(int us, double tempo, double beat) => follow(p, us, tempo, beat);
    public void Dispose() { if (p != 0) stopClock(p); p = 0; }
}
class Input(MMDevice source, bool loop) : WasapiCapture(source, true, 20)
{
    protected override AudioClientStreamFlags GetAudioClientStreamFlags() =>
        base.GetAudioClientStreamFlags() | (loop ? AudioClientStreamFlags.Loopback : 0);
}

class Playout(int target, Action<Frame, int> align) : IWaveProvider
{
    public WaveFormat WaveFormat => Codec.Format;
    readonly ConcurrentQueue<Frame> q = new();
    public int Queued => q.Count * 5;
    public int Gaps, Drops;
    public void Push(Frame f)
    {
        q.Enqueue(f);
        if (Queued > target + 60) while (Queued > target + 10 && q.TryDequeue(out _)) Drops++;
    }
    Frame? current;
    int pos;
    bool primed;
    public int Read(byte[] data, int offset, int count)
    {
        int written = 0;
        while (written < count)
        {
            if (current == null)
            {
                if (!primed && Queued < target) break;
                if (!q.TryDequeue(out current)) { primed = false; Gaps++; break; }
                primed = true;
                align(current, (int)(written * 1000000L / 384000));
                pos = 0;
            }
            int n = Math.Min(count - written, Codec.Bytes - pos);
            Buffer.BlockCopy(current.Audio, pos, data, offset + written, n);
            written += n; pos += n;
            if (pos == Codec.Bytes) current = null;
        }
        Array.Clear(data, offset + written, count - written);
        return count;
    }
}



