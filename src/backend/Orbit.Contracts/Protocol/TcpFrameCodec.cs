using System.Buffers.Binary;
using System.Text.Json;
namespace Orbit.Contracts.Protocol;

public sealed class ProtocolFramingException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Frame: 4-byte big-endian length, then UTF-8 JSON. Callers must serialize concurrent writes.</summary>
public static class TcpFrameCodec
{
    public const int MaxPayloadBytes = 1_048_576;

    public static async Task WriteAsync(Stream stream, ProtocolEnvelope envelope, CancellationToken ct = default)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(envelope, ProtocolJson.Options);
        Check((uint)body.Length);
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)body.Length);
        body.CopyTo(frame, 4);
        await stream.WriteAsync(frame, ct);
        await stream.FlushAsync(ct);
    }

    /// <returns>null on a clean EOF between frames.</returns>
    public static async Task<ProtocolEnvelope?> ReadAsync(Stream stream, CancellationToken ct = default)
    {
        var header = new byte[4];
        var read = await stream.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false, ct);
        if (read == 0) return null;
        if (read < 4) throw new ProtocolFramingException("Connection closed inside a frame header.");
        var length = BinaryPrimitives.ReadUInt32BigEndian(header);
        Check(length);
        var body = new byte[length];
        try
        {
            await stream.ReadExactlyAsync(body, ct);
            return JsonSerializer.Deserialize<ProtocolEnvelope>(body, ProtocolJson.Options)
                ?? throw new ProtocolFramingException("Frame body was JSON null.");
        }
        catch (EndOfStreamException ex) { throw new ProtocolFramingException("Connection closed inside a frame body.", ex); }
        catch (JsonException ex) { throw new ProtocolFramingException("Frame body is not a valid envelope.", ex); }
    }

    private static void Check(uint length)
    {
        if (length is 0 or > MaxPayloadBytes) throw new ProtocolFramingException($"Invalid payload length {length}.");
    }
}
