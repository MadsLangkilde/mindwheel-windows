using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

/// <summary>A binary frame: a 4-byte big-endian header length, a JSON header, then the payload (audio, screenshots, files).</summary>
public sealed class BinaryFrame(JsonObject header, byte[] payload)
{
    public const int MaxHeader = 64 * 1024;

    public JsonObject Header { get; } = header;
    public byte[] Payload { get; } = payload;

    public string? Kind => Header.Str("kind");
    public long Seq => Header.Long("seq") ?? 0;
    public string? Format => Header.Str("format");
    public bool IsLast => Header.Bool("last") == true;

    public byte[] Encode()
    {
        var h = Encoding.UTF8.GetBytes(Header.ToJsonString());
        var bytes = new byte[4 + h.Length + Payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(bytes, h.Length);
        h.CopyTo(bytes, 4);
        Payload.CopyTo(bytes, 4 + h.Length);
        return bytes;
    }

    public static BinaryFrame? Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4) return null;
        var len = BinaryPrimitives.ReadInt32BigEndian(bytes);
        if (len <= 0 || len > MaxHeader || 4 + len > bytes.Length) return null;
        var header = Wire.ParseObject(Encoding.UTF8.GetString(bytes.Slice(4, len)));
        return header is null ? null : new BinaryFrame(header, bytes[(4 + len)..].ToArray());
    }

    /// <summary>Microphone audio for an API voice engine: PCM16 mono. remote-api.md says 16 kHz for phones; engine-host.md says 24 kHz for the shell.</summary>
    public static BinaryFrame Voice(string conversation, long seq, byte[] pcm, string format = "pcm16k") =>
        new(Wire.Of(("kind", "voice"), ("conversation", conversation), ("format", format), ("seq", seq)), pcm);

    public static BinaryFrame Screen(string meeting, long seq, byte[] jpeg) =>
        new(Wire.Of(("kind", "screen"), ("meeting", meeting), ("format", "jpeg"), ("seq", seq)), jpeg);

    /// <summary>
    /// Captured meeting audio for the engine to transcribe. Not in the protocol yet: Windows' recogniser only listens to
    /// the default microphone, so computer audio has to go to the engine as audio (see README, open questions).
    /// </summary>
    public static BinaryFrame MeetingAudio(string source, long seq, byte[] pcm16k) =>
        new(Wire.Of(("kind", "audio"), ("source", source), ("format", "pcm16k"), ("seq", seq)), pcm16k);
}
