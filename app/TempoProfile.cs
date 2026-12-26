using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BeatBridge;

enum TempoKind { Link, Osc, Off, Mixxx }

sealed record TempoProfile(string Name, TempoKind Kind, string Help, bool Single = false)
{
    public string Label => Name + (Kind == TempoKind.Link ? "   ·   Link BPM + phase" : "");
    public static TempoProfile[] Choices(bool send)
    {
        var profiles = new List<TempoProfile>();
        void App(string name, string guide) =>
            profiles.Add(new(name, TempoKind.Link, guide + (send
                ? " Keep only this Link peer enabled. Link exposes a shared clock, not app names."
                : " All enabled local Link peers follow the same clock."), send));
        if (!send) App("Resolume", "Choose View → Show Ableton Link, then click Link in the toolbar.");
        App("djay Pro", "Enable Ableton Link in djay Pro settings and play a deck with SYNC on. No Ableton Live installation needed.");
        App("Serato DJ Pro", "Connect primary hardware, enable SYNC and Snap to Beatgrid in DJ Preferences, then click Link.");
        App("VirtualDJ", "Activate the Ableton Link effect on the Master panel.");
        if (send) profiles.Add(new("Mixxx · MIDI for light", TempoKind.Mixxx,
            "In Mixxx → Preferences → Controllers, enable MIDI for light on a dedicated virtual MIDI port with Beat and BPM on. Pick the same port here. The first beat starts the four-count."));
        if (send) App("Resolume", "Choose View → Show Ableton Link, enable Link and set the composition BPM.");
        App("Ableton Live", "Enable Link in Live’s preferences and turn on Link in the transport bar.");
        profiles.Add(new("Shared Link session", TempoKind.Link, "Any number of Link peers can participate. All share tempo and four-beat phase."));
        if (!send) profiles.Add(new("Resolume OSC   ·   BPM only", TempoKind.Osc,
            "Enable OSC input in Resolume and match its port. Sends tempo to 127.0.0.1 only. Turn off Link in Resolume for independent control."));
        profiles.Add(new(send ? "Audio only" : "Display only", TempoKind.Off,
            send ? "Send the selected audio without joining Link." : "Show incoming BPM without controlling other applications."));
        return profiles.ToArray();
    }
    public double SourceTempo(int count, double bpm) =>
        Kind == TempoKind.Link && count > 0 && (!Single || count == 1) ? bpm : 0;
}

sealed class TempoOutput : IDisposable
{
    readonly UdpClient socket = new(AddressFamily.InterNetwork);
    readonly IPEndPoint target;
    readonly byte[] message;
    readonly System.Threading.Timer timer;
    double latest;
    volatile bool failed;
    public bool Failed => failed;
    public TempoOutput(int port)
    {
        target = new IPEndPoint(IPAddress.Loopback, port);
        var address = Encoding.ASCII.GetBytes("/composition/tempocontroller/tempo");
        int padded = (address.Length + 4) & ~3;
        message = new byte[padded + 8];
        address.CopyTo(message, 0);
        message[padded] = (byte)',';
        message[padded + 1] = (byte)'f';
        timer = new System.Threading.Timer(_ => Flush(), null, 0, 50);
    }
    public void Update(double bpm) => Volatile.Write(ref latest, bpm);
    void Flush()
    {
        double value = Interlocked.Exchange(ref latest, 0);
        if (value is < 2 or > 500) return;
        lock (message)
        {
            BinaryPrimitives.WriteSingleBigEndian(message.AsSpan(message.Length - 4), (float)value);
            try { socket.Send(message, message.Length, target); failed = false; }
            catch (SocketException) { failed = true; }
            catch (ObjectDisposedException) { }
        }
    }
    public void Dispose() { timer.Dispose(); socket.Dispose(); }
}
