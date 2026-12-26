using System.Security.Cryptography;
using System.Text.Json;
using System.IO;
namespace BeatBridge;

class Preferences
{
    public bool TrustProxy;
    [System.Text.Json.Serialization.JsonIgnore]
    public ConnectionGuard Access { get; } = new();
    public AccessState History { get => Access.Snapshot(); set => Access.Restore(value); }
    public bool VjHosts = true;
    public string SourceProfile = "djay Pro", DestinationProfile = "Resolume";
    public string OscPort = "7000";
    public string MidiPort = "";
    public int Role, Mode, Quality, Buffer = 2;
    public string Input = "", Output = "", Host = "", Join = "", Trim = "0", Port = "47820";
    public byte[] Key = RandomNumberGenerator.GetBytes(32);
    public byte[] Identity = NewId();
    public Dictionary<string, DateTimeOffset> Trusted = new();
    static byte[] NewId()
    {
        using var id = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return id.ExportPkcs8PrivateKey();
    }
    public static string Fingerprint(byte[] pub) => Convert.ToHexString(SHA256.HashData(pub));
    public string MyId()
    {
        using var id = ECDsa.Create();
        id.ImportPkcs8PrivateKey(Identity, out _);
        return Fingerprint(id.ExportSubjectPublicKeyInfo());
    }
    static readonly string FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rycia", "Beat Link", "settings.bin");
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    public bool Allowed(string id) => Trusted.TryGetValue(id, out var expiry) && expiry > DateTimeOffset.UtcNow;
    public static Preferences Load(string? path = null)
    {
        path ??= FileName;
        if (!File.Exists(path)) return new();
        var raw = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<Preferences>(raw, Json) ?? throw new InvalidDataException();
    }
    public void Save(string? path = null)
    {
        path ??= FileName;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this, Json), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(path + ".tmp", data);
        File.Move(path + ".tmp", path, true);
    }
}
