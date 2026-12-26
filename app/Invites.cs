using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace BeatBridge;

record Invitation(string Address, bool Send, string Secret)
{
    const string Prefix = "beatlink://join/";
    public string Encode() => Prefix + (Send ? "dj/" : "vj/") + Convert.ToHexString(Encoding.UTF8.GetBytes(Address)) + "/" + Secret;
    public static Invitation Parse(string raw)
    {
        if (raw.Length > 4096 || !raw.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) throw new FormatException();
        var fields = raw[Prefix.Length..].Split('/');
        if (fields.Length != 3 || fields[0] is not ("dj" or "vj") || fields[2].Length != 64) throw new FormatException();
        _ = Convert.FromHexString(fields[2]);
        var text = Encoding.UTF8.GetString(Convert.FromHexString(fields[1]));
        if (text.Any(c => c > 127) || text.Any(char.IsControl)) throw new FormatException();
        var uri = Session.Endpoint(text, 47820);
        if (uri.AbsoluteUri != text || uri.Host.Length == 0) throw new FormatException();
        return new(text, fields[0] == "dj", fields[2]);
    }
    public static void Register()
    {
        using var root = Registry.CurrentUser.CreateSubKey(@"Software\Classes\beatlink");
        root.SetValue("", "URL:Beat Link");
        root.SetValue("URL Protocol", "");
        using var cmd = root.CreateSubKey(@"shell\open\command");
        cmd.SetValue("", $"\"{Environment.ProcessPath}\" \"%1\"");
    }
}

sealed class InviteSlot
{
    readonly object gate = new();
    byte[]? key;
    DateTimeOffset expires;
    string? bound;
    public string Issue(string address, bool hostSends)
    {
        lock (gate)
        {
            key = RandomNumberGenerator.GetBytes(32);
            bound = null;
            expires = DateTimeOffset.UtcNow.AddMinutes(10);
            return new Invitation(address, !hostSends, Convert.ToHexString(key)).Encode();
        }
    }
    public byte[]? Current() { lock (gate) return DateTimeOffset.UtcNow < expires ? key : null; }
    public bool First(byte[] value) { lock (gate) return key == value && bound == null; }
    public bool Eligible(byte[] value, string device) { lock (gate) return Current() == value && (bound == null || bound == device); }
    public bool Bind(byte[] value, string device)
    {
        lock (gate)
        {
            if (!Eligible(value, device)) return false;
            if (bound == null) expires = DateTimeOffset.UtcNow.AddDays(1);
            bound = device;
            return true;
        }
    }
    public void Cancel(byte[] value) { lock (gate) if (value == key) key = null; }
}

static class InvitePipe
{
    static string Name => "Rycia.BeatLink." + System.Diagnostics.Process.GetCurrentProcess().SessionId;
    public static void Forward(string value)
    {
        using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        pipe.Connect(3000);
        using var writer = new BinaryWriter(pipe);
        writer.Write(Encoding.ASCII.GetBytes(value));
    }
    public static async Task Listen(Action<string> show, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(3000);
                var data = new byte[4097];
                int n = await server.ReadAtLeastAsync(data.AsMemory(), data.Length, false, timeout.Token);
                if (n > 0 && n < 4097) show(Encoding.ASCII.GetString(data, 0, n));
            }
            catch (OperationCanceledException) { }
            catch (IOException) { await Task.Delay(500); }
            catch (UnauthorizedAccessException) { return; }
        }
    }
}
