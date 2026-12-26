using Concentus;
using Concentus.Enums;
using NAudio.Wave;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace BeatBridge;

record Frame(long Id, double Bpm, double Beat, byte[] Audio, string Source);

sealed class Codec : IDisposable
{
    public const int Samples = 240;
    public const int Bytes = Samples * 8;
    public static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    readonly AesGcm cipher;
    readonly IOpusEncoder? encode;
    IOpusDecoder? decode;

    public Codec(byte[] secret, bool compress = false)
    {
        cipher = new AesGcm(secret, 16);
        if (compress)
        {
            encode = OpusCodecFactory.CreateEncoder(48000, 2, OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
            encode.Bitrate = 320000;
        }
    }

    public byte[] Seal(Frame frame)
    {
        using var memory = new MemoryStream(2200);
        using var writer = new BinaryWriter(memory, Encoding.UTF8);
        writer.Write(frame.Id);
        writer.Write(frame.Bpm);
        writer.Write(frame.Beat);
        writer.Write(frame.Source);
        writer.Write(encode != null);
        if (encode == null) writer.Write(frame.Audio);
        else
        {
            Span<byte> scratch = stackalloc byte[1275];
            int bytes = encode.Encode(MemoryMarshal.Cast<byte, float>(frame.Audio.AsSpan()), Samples, scratch, scratch.Length);
            writer.Write(scratch[..bytes]);
        }
        int length = checked((int)memory.Length);
        var packet = new byte[28 + length];
        var nonce = packet.AsSpan(0, 12);
        RandomNumberGenerator.Fill(nonce);
        cipher.Encrypt(nonce, memory.GetBuffer().AsSpan(0, length), packet.AsSpan(28), packet.AsSpan(12, 16));
        return packet;
    }

    public Frame Open(byte[] packet)
    {
        if (packet.Length < 55 || packet.Length > 8192) throw new InvalidDataException();
        var plain = new byte[packet.Length - 28];
        cipher.Decrypt(packet.AsSpan(0, 12), packet.AsSpan(28), packet.AsSpan(12, 16), plain);
        using var memory = new MemoryStream(plain);
        using var reader = new BinaryReader(memory);
        long seq = reader.ReadInt64();
        double tempo = reader.ReadDouble(), position = reader.ReadDouble();
        string source = reader.ReadString();
        if (!double.IsFinite(position) || !double.IsFinite(tempo) || tempo < 0 || tempo > 1000)
            throw new InvalidDataException("Invalid clock");
        bool compressed = reader.ReadBoolean();
        var audio = reader.ReadBytes(8192);
        if (compressed)
        {
            decode ??= OpusCodecFactory.CreateDecoder(48000, 2);
            var decoded = new byte[Bytes];
            int count = decode.Decode(audio.AsSpan(), MemoryMarshal.Cast<byte, float>(decoded.AsSpan()), Samples, false);
            if (count != Samples) throw new InvalidDataException("Bad Opus block");
            audio = decoded;
        }
        if (audio.Length != Bytes) throw new InvalidDataException("Bad PCM block");
        return new Frame(seq, tempo, position, audio, source);
    }

    public void Dispose()
    {
        cipher.Dispose();
        encode?.Dispose();
        decode?.Dispose();
    }
}
