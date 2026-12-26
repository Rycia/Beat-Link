using System.Net;

namespace BeatBridge;

record HistoryRow(DateTimeOffset When, string Peer, string Event, string Device)
{
    public string LocalTime => When.ToLocalTime().ToString("MMM dd HH:mm:ss");
    public string Label => $"{LocalTime}    •    {Peer}    •    {Event}    {Device}";
}
record BanRow(string Peer, DateTimeOffset Until)
{
    public string Expires => Until.ToLocalTime().ToString("MMM dd HH:mm:ss");
    public string Label => $"{Peer}    •    Expires {Expires}";
}
record AccessState(HistoryRow[] Events, BanRow[] Bans);

sealed class ConnectionGuard
{
    public const string Shared = "Proxy · unknown IP";
    readonly object gate = new();
    readonly Queue<DateTimeOffset> global = new();
    readonly Dictionary<string, Queue<DateTimeOffset>> attempts = new(), failures = new();
    readonly Dictionary<string, DateTimeOffset> bans = new();
    readonly Queue<HistoryRow> history = new();
    readonly Func<DateTimeOffset> time;
    public ConnectionGuard(Func<DateTimeOffset>? now = null) => time = now ?? (() => DateTimeOffset.UtcNow);

    public static string Identify(int mode, IPAddress? socket, string? cloud, string? proxy, bool trustProxy)
    {
        IPAddress? ip = socket;
        if (mode != 1)
        {
            if (socket == null || !IPAddress.IsLoopback(socket)) return Shared;
            string? header = mode == 0 ? cloud : trustProxy ? proxy : null;
            if (!IPAddress.TryParse(header, out ip) || IPAddress.IsLoopback(ip)) return Shared;
        }
        if (ip == null) return Shared;
        return (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
    }
    static void Trim(Queue<DateTimeOffset> q, DateTimeOffset cutoff)
    {
        while (q.TryPeek(out var t) && t <= cutoff) q.Dequeue();
    }
    static Queue<DateTimeOffset> Bucket(Dictionary<string, Queue<DateTimeOffset>> map, string address, DateTimeOffset cutoff)
    {
        foreach (var pair in map)
        {
            Trim(pair.Value, cutoff);
            if (pair.Value.Count == 0) map.Remove(pair.Key);
        }
        if (!map.TryGetValue(address, out var q)) map[address] = q = new();
        return q;
    }
    public void Log(string peer, string action, string device = "")
    {
        lock (gate)
        {
            if (history.Count >= 200) history.Dequeue();
            history.Enqueue(new(time(), peer, action, device[..Math.Min(16, device.Length)]));
        }
    }
    void Expire(DateTimeOffset now)
    {
        foreach (var pair in bans)
            if (pair.Value <= now) bans.Remove(pair.Key);
    }
    public int RetrySeconds(string peer)
    {
        lock (gate)
        {
            var now = time();
            Expire(now);
            int Reject(string message, DateTimeOffset end)
            {
                Log(peer, message);
                return Math.Max(1, (int)Math.Ceiling((end - now).TotalSeconds));
            }
            if (bans.TryGetValue(peer, out var until)) return Reject("Blocked · temporary ban", until);
            Trim(global, now.AddMinutes(-1));
            if (global.Count >= 60) return Reject("Host rate limit", global.Peek().AddMinutes(1));
            if (peer != Shared)
            {
                var q = Bucket(attempts, peer, now.AddMinutes(-1));
                if (q.Count >= 12) return Reject("IP rate limit", q.Peek().AddMinutes(1));
                q.Enqueue(now);
            }
            global.Enqueue(now);
            Log(peer, "Incoming attempt");
            return 0;
        }
    }
    public void Invalid(string peer)
    {
        lock (gate)
        {
            Log(peer, "Authentication failed");
            if (peer == Shared || bans.ContainsKey(peer)) return;
            var now = time();
            var q = Bucket(failures, peer, now.AddMinutes(-5));
            q.Enqueue(now);
            if (q.Count < 5) return;
            bans[peer] = now.AddMinutes(15);
            failures.Remove(peer);
            Log(peer, "Banned for 15 minutes");
        }
    }
    public bool Blocked(string peer)
    {
        lock (gate) { Expire(time()); return bans.ContainsKey(peer); }
    }
    public void Lift(string peer)
    {
        lock (gate)
        {
            if (!bans.Remove(peer)) return;
            attempts.Remove(peer);
            failures.Remove(peer);
            Log(peer, "Ban lifted");
        }
    }
    public void Clear() { lock (gate) history.Clear(); }
    public AccessState Snapshot()
    {
        lock (gate)
        {
            Expire(time());
            return new(history.Reverse().ToArray(), bans.Select(p => new BanRow(p.Key, p.Value)).ToArray());
        }
    }
    public void Restore(AccessState state)
    {
        lock (gate)
        {
            history.Clear(); bans.Clear();
            foreach (var row in state.Events.Take(200).Reverse()) history.Enqueue(row);
            foreach (var row in state.Bans) if (row.Until > time()) bans[row.Peer] = row.Until;
        }
    }
}
