using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
namespace BeatBridge;

record Options(string Device, bool Loop, bool Compact, int Buffer, int Trim, int Mode, int Port, string Address, string Secret);
partial class Session(Options o, Action<string> invite, Preferences prefs, Func<string, string, CancellationToken, Task<bool>> approve)
{
    public volatile string Status = "Starting…";
    public volatile string Stats = "";
    public volatile float Peak;
    public volatile int Pulse = -1;
    public volatile float Cycle;
    public volatile string Tempo = "Waiting for Link";
    int busy;
    public bool Transmit { get; init; }
    readonly ConnectionGuard guard = prefs.Access;
    public readonly InviteSlot Invitations = new();
    public bool RequirePrompt { get; private set; }
    public static Uri Endpoint(string text, int port)
    {
        text = text.Trim();
        if (IPAddress.TryParse(text, out var ip)) text = ip.ToString().Contains(':') ? "[" + ip + "]" : ip.ToString();
        var uri = new Uri(text.Contains("://") ? text : $"ws://{text}");
        if (uri.Scheme != "ws" && uri.Scheme != "wss" || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
            throw new FormatException("Enter a hostname, IP address or ws:// or wss:// URL.");
        var b = new UriBuilder(uri);
        if (!text.Contains("://") && uri.IsDefaultPort) b.Port = port;
        if (b.Path == "/") b.Path = "/beat";
        return b.Uri;
    }
    public static async Task<byte[]> Receive(WebSocket ws, CancellationToken ct)
    {
        var data = new byte[8192]; int n = 0;
        while (n < data.Length)
        {
            var r = await ws.ReceiveAsync(data.AsMemory(n), ct);
            if (r.MessageType != WebSocketMessageType.Binary) throw new IOException("Peer disconnected.");
            n += r.Count;
            if (r.EndOfMessage) return data[..n];
        }
        throw new IOException("Frame too large.");
    }
    public async Task<(byte[] Key, string Id)> Handshake(WebSocket ws, byte[] key, bool host, CancellationToken ct)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(8000);
        var t = timer.Token;
        var challenge = host ? RandomNumberGenerator.GetBytes(32) : await Receive(ws, t);
        if (challenge.Length != 32) throw new IOException("Invalid handshake.");
        using var id = ECDsa.Create();
        byte[] pub;
        byte[] signature;
        if (host)
        {
            await ws.SendAsync(challenge, WebSocketMessageType.Binary, true, t);
            var reply = await Receive(ws, t);
            if (reply.Length != 155) throw new InvalidDataException("Invalid identity");
            pub = reply[..91];
            signature = reply[91..];
            id.ImportSubjectPublicKeyInfo(pub, out var used);
            var proof = HMACSHA256.HashData(key.AsSpan(), [1, .. challenge, .. pub]);
            if (used != 91 || !id.VerifyHash(proof, reply.AsSpan(91))) throw new CryptographicException("Incorrect key.");
        }
        else
        {
            id.ImportPkcs8PrivateKey(prefs.Identity, out _);
            pub = id.ExportSubjectPublicKeyInfo();
            var proof = HMACSHA256.HashData(key.AsSpan(), [1, .. challenge, .. pub]);
            signature = id.SignHash(proof);
            byte[] reply = [.. pub, .. signature];
            await ws.SendAsync(reply, WebSocketMessageType.Binary, true, t);
        }
        return (HMACSHA256.HashData(key.AsSpan(), [2, .. challenge, .. pub, .. signature]), Preferences.Fingerprint(pub));
    }

    void Meter(Frame f, int peers, string extra)
    {
        Analyzer.Push(f.Audio);
        Cycle = f.Bpm > 0 ? (float)((f.Beat % 4 + 4) % 4) : 0;
        float max = 0;
        foreach (var x in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(f.Audio.AsSpan())) max = Math.Max(max, Math.Abs(x));
        Peak = Math.Max(Peak * .84f, max);
        Pulse = f.Bpm > 0 ? ((int)Math.Floor(f.Beat) % 4 + 4) % 4 : -1;
        if (f.Id % 10 == 0 || f.Id == 1)
        {
            Tempo = f.Bpm > 0 ? $"{f.Bpm:F2} BPM" : "Audio only · no DJ clock";
            if (Transmit && Timing.Single && peers > 1) Tempo = "Multiple Link peers · timing paused";
            if (Transmit && Timing.Kind == TempoKind.Off) Tempo = "Audio only";
            if (Transmit && Timing.Kind == TempoKind.Mixxx && f.Bpm == 0) Tempo = "Waiting for Mixxx";
            Stats = Timing.Kind switch
            {
                TempoKind.Link => $"{Timing.Name} preset · {peers} Link peers · " + extra,
                TempoKind.Osc => $"Resolume OSC · localhost:{OscPort} · " + extra,
                TempoKind.Mixxx => $"Mixxx · {MidiPort} · " + extra,
                _ => Timing.Name + " · " + extra
            };
        }
    }
    public async Task Host(CancellationToken ct)
    {
        var key = prefs.Key;
        var secret = Convert.ToHexString(key);
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k =>
        {
            k.Limits.MaxConcurrentConnections = 8;
            k.Limits.MaxConcurrentUpgradedConnections = 4;
            if (o.Mode == 1) k.ListenAnyIP(o.Port);
            else k.Listen(IPAddress.Loopback, o.Mode == 0 ? 0 : o.Port);
        });
        await using var server = b.Build();
        server.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(5), KeepAliveTimeout = TimeSpan.FromSeconds(8) });
        server.Run(async ctx =>
        {
            if (ctx.Request.Path != "/beat" || !ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 404; return; }
            var address = ConnectionGuard.Identify(o.Mode, ctx.Connection.RemoteIpAddress,
                ctx.Request.Headers["CF-Connecting-IP"].ToString(), ctx.Request.Headers["X-Real-IP"].ToString(), prefs.TrustProxy);
            int wait = guard.RetrySeconds(address);
            if (wait > 0)
            {
                ctx.Response.StatusCode = 429;
                ctx.Response.Headers.RetryAfter = wait.ToString();
                return;
            }
            bool invited = ctx.Request.Headers["BeatLink-Invite"] == "1";
            var credential = invited ? Invitations.Current() : key;
            if (credential == null) { guard.Log(address, "Expired invite"); ctx.Response.StatusCode = 410; return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, ctx.RequestAborted);
            byte[] session; string id;
            try { (session, id) = await Handshake(ws, credential, true, linked.Token); }
            catch (Exception ex) when (ex is CryptographicException or InvalidDataException or ArgumentException)
            {
                guard.Invalid(address);
                try { await ws.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Authentication failed", ct); } catch { }
                return;
            }
            catch { guard.Log(address, "Handshake interrupted"); return; }
            if (guard.Blocked(address)) return;
            if (Interlocked.Exchange(ref busy, 1) != 0) { guard.Log(address, "Host busy", id); return; }
            bool active = false;
            try
            {
                RequirePrompt = invited && Invitations.First(credential);
                bool eligible = !invited || Invitations.Eligible(credential, id);
                bool accepted = eligible && await approve(id, address, linked.Token);
                if (invited && accepted) accepted = Invitations.Bind(credential, id);
                if (invited && eligible && !accepted) Invitations.Cancel(credential);
                guard.Log(address, accepted ? "Approved" : "Declined", id);
                byte verdict = !accepted ? (byte)0 : Transmit ? (byte)1 : (byte)2;
                byte[] notice = [verdict, .. HMACSHA256.HashData(session.AsSpan(), [3, verdict])];
                await ws.SendAsync(notice, WebSocketMessageType.Binary, true, linked.Token);
                active = accepted;
                if (accepted && !Transmit) await Play(ws, session, linked.Token, () => { });
                else if (accepted) await Send(ws, session, linked.Token);
                else Status = "Declined · waiting for connection";
            }
            catch (Exception e) { Status = "Disconnected · " + e.GetBaseException().Message; }
            finally { if (active) guard.Log(address, "Disconnected", id); RequirePrompt = false; Pulse = -1; Peak = 0; Tempo = "Waiting for Link"; Stats = "Waiting for connection"; Interlocked.Exchange(ref busy, 0); }
        });
        await server.StartAsync(ct);
        Process? tunnel = null;
        try
        {
            string url;
            if (o.Mode == 0)
            {
                Status = "Opening temporary tunnel…";
                var addr = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
                var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                tunnel = new Process
                {
                    StartInfo = new(Path.Combine(AppContext.BaseDirectory, "cloudflared.exe"),
                    $"tunnel --no-autoupdate --url {addr}")
                    { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true },
                    EnableRaisingEvents = true
                };
                tunnel.ErrorDataReceived += (_, e) =>
                {
                    var m = Regex.Match(e.Data ?? "", @"https://([a-z0-9-]+\.trycloudflare\.com)");
                    if (m.Success) ready.TrySetResult("wss://" + m.Groups[1].Value + "/beat");
                };
                tunnel.Exited += (_, _) => ready.TrySetException(new IOException("Tunnel stopped. Check outbound connectivity or try direct mode."));
                tunnel.Start(); tunnel.BeginErrorReadLine();
                url = await ready.Task.WaitAsync(TimeSpan.FromSeconds(45), ct);
            }
            else url = Endpoint(o.Address, o.Port).AbsoluteUri;
            invite(url + "#" + secret);
            Status = "Ready · waiting for connection";
            if (tunnel != null) { await tunnel.WaitForExitAsync(ct); throw new IOException("Tunnel closed. Start again."); }
            await Task.Delay(-1, ct);
        }
        finally
        {
            if (tunnel != null) { try { if (!tunnel.HasExited) tunnel.Kill(); } catch { } tunnel.Dispose(); }
            await server.StopAsync(TimeSpan.FromSeconds(3));
        }
    }
    public async Task Join(CancellationToken ct)
    {
        var uri = Endpoint(o.Address, o.Port);
        bool invited = o.Secret.StartsWith("i:");
        var key = Convert.FromHexString((invited ? o.Secret[2..] : o.Secret).Trim());
        if (key.Length != 32) throw new FormatException("Paste the host's invitation with its 64-character key.");
        using var retry = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = retry.Token;
        var down = Stopwatch.StartNew();
        retry.CancelAfter(TimeSpan.FromMinutes(10));
        int failures = 0;
        while (!ct.IsCancellationRequested)
        {
            bool streaming = false;
            try
            {
                using var ws = new ClientWebSocket();
                if (invited) ws.Options.SetRequestHeader("BeatLink-Invite", "1");
                ws.Options.CollectHttpResponseDetails = true;
                guard.Log(uri.Authority, "Joining");
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(5);
                ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(8);
                Status = "Connecting to " + uri.Host;
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                attempt.CancelAfter(12000);
                try { await ws.ConnectAsync(uri, attempt.Token); }
                catch (WebSocketException) when (ws.HttpStatusCode is HttpStatusCode.Gone or HttpStatusCode.TooManyRequests)
                {
                    guard.Log(uri.Authority, "Host rejected request");
                    if (ws.HttpStatusCode == HttpStatusCode.TooManyRequests &&
                        ws.HttpResponseHeaders?.TryGetValue("Retry-After", out var values) == true &&
                        int.TryParse(values.FirstOrDefault(), out var seconds) && seconds is > 0 and <= 60)
                    {
                        Status = $"Rate limited · retrying in {seconds}s";
                        await Task.Delay(seconds * 1000, token);
                        continue;
                    }
                    throw new InvalidOperationException(ws.HttpStatusCode == HttpStatusCode.Gone ? "Invite expired. Ask for a new link." : "Host rate limit or temporary ban. Try again later.");
                }
                var (session, id) = await Handshake(ws, key, false, attempt.Token);
                Status = "Awaiting approval · device " + id[..16];
                byte[] decision;
                try { decision = await Receive(ws, token); }
                catch (IOException) when (ws.CloseStatus == WebSocketCloseStatus.PolicyViolation)
                {
                    guard.Log(uri.Authority, "Authentication failed");
                    throw new InvalidOperationException("Authentication failed. Request a fresh invite.");
                }
                if (decision.Length != 33 || !CryptographicOperations.FixedTimeEquals(
                    decision.AsSpan(1), HMACSHA256.HashData(session.AsSpan(), [3, decision[0]])))
                    throw new InvalidOperationException("Host verification failed.");
                if (decision[0] == 0) { guard.Log(uri.Authority, "Declined by host"); throw new InvalidOperationException("Connection declined."); }
                guard.Log(uri.Authority, "Host accepted");
                if (decision[0] != (Transmit ? 2 : 1)) throw new InvalidOperationException("Choose one DJ and one VJ.");
                void Active()
                {
                    streaming = true;
                    failures = 0;
                    retry.CancelAfter(Timeout.Infinite);
                }
                if (Transmit)
                {
                    Active();
                    await Send(ws, session, token);
                    throw new IOException("Host disconnected.");
                }
                else await Play(ws, session, token, Active);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is WebSocketException or IOException or OperationCanceledException)
            {
                guard.Log(uri.Authority, "Disconnected · retry");
                if (token.IsCancellationRequested) break;
                if (streaming)
                {
                    down.Restart();
                    retry.CancelAfter(TimeSpan.FromMinutes(10));
                }
                int wait = Math.Min(10, 1 << Math.Min(failures++, 4));
                Status = $"Retry in {wait}s · {Math.Max(0, 600 - (int)down.Elapsed.TotalSeconds)}s left · check address and key";
                Peak = 0; Pulse = -1; Stats = ""; Tempo = "Waiting for Link";
                try { await Task.Delay(wait * 1000, token); } catch (OperationCanceledException) { break; }
            }
            finally { if (streaming) guard.Log(uri.Authority, "Session closed"); }
        }
        if (!ct.IsCancellationRequested) throw new TimeoutException("Disconnected for 10 minutes. Connect to try again.");
    }

}

