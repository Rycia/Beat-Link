using NAudio.Midi;
using System.Diagnostics;

namespace BeatBridge;

// Mixxx res/controllers/Midi_for_light-scripts.js sends note 50 then note 52.
sealed class MixxxClock
{
    long pulse, tempoStamp;
    int index, channel;
    double bpm;
    readonly object gate = new();
    bool align;
    public void NextBar() { lock (gate) align = true; }
    public void Message(int raw, long now)
    {
        if ((raw & 0xf0) != 0x90) return;
        int key = (raw >> 8) & 127, velocity = (raw >> 16) & 127;
        lock (gate)
        {
            if (key == 50 && velocity != 0)
            {
                double elapsed = (now - pulse) / (double)Stopwatch.Frequency;
                if (pulse != 0 && elapsed < .12) return;
                bool restart = pulse == 0 || elapsed > Timeout;
                index = restart || align ? 0 : index + 1;
                align = false;
                if (restart) bpm = 0;
                pulse = now;
                channel = raw & 15;
            }
            else if (key == 52 && channel == (raw & 15) && pulse != 0 &&
                now >= pulse && now - pulse < Stopwatch.Frequency / 10)
            {
                bpm = velocity + 50;
                tempoStamp = now;
            }
        }
    }
    double Timeout => bpm > 0 ? 96 / bpm : 2;
    public (double Bpm, double Beat) At(long now, int captureUs)
    {
        lock (gate)
        {
            double age = (now - pulse) / (double)Stopwatch.Frequency;
            if (bpm == 0 || age > Timeout || (now - tempoStamp) / (double)Stopwatch.Frequency > Timeout)
                return (0, 0);
            return (bpm, index + (age + captureUs / 1e6) * bpm / 60);
        }
    }
}

sealed class MixxxInput : IDisposable
{
    public readonly MixxxClock Clock = new();
    readonly MidiIn port;
    public static string[] Ports() => Enumerable.Range(0, MidiIn.NumberOfDevices)
        .Select(i => MidiIn.DeviceInfo(i).ProductName).ToArray();
    public MixxxInput(string selected)
    {
        int number = Array.IndexOf(Ports(), selected);
        if (number < 0) throw new InvalidOperationException("Mixxx MIDI port missing. Rescan devices.");
        port = new MidiIn(number);
        port.MessageReceived += (_, msg) => Clock.Message(msg.RawMessage, Stopwatch.GetTimestamp());
        try { port.Start(); } catch { port.Dispose(); throw; }
    }
    public void Dispose() => port.Dispose();
}
