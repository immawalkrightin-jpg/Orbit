using Orbit.Contracts.Protocol;
using Xunit;
namespace Orbit.UnitTests.Protocol;

public class TcpFrameCodecTests
{
    private sealed class Chunked(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default) =>
            base.ReadAsync(b[..Math.Min(b.Length, 1)], ct);
    }

    private static async Task<byte[]> Frames(params MessageType[] types)
    {
        var s = new MemoryStream();
        foreach (var t in types) await TcpFrameCodec.WriteAsync(s, ProtocolEnvelope.Create(t, new HeartbeatPayload("n", 1)));
        return s.ToArray();
    }

    [Fact]
    public async Task RoundTripsEveryType_Coalesced_AndFragmented()
    {
        var types = Enum.GetValues<MessageType>();
        var bytes = await Frames(types);
        foreach (Stream s in new Stream[] { new MemoryStream(bytes), new Chunked(bytes) })
        {
            foreach (var t in types)
            {
                var e = await TcpFrameCodec.ReadAsync(s);
                Assert.Equal(t, e!.Type);
                Assert.Equal("n", e.GetPayload<HeartbeatPayload>().NodeId);
            }
            Assert.Null(await TcpFrameCodec.ReadAsync(s));
        }
    }

    [Theory]
    [InlineData(new byte[] { 0, 0, 0, 0 })]
    [InlineData(new byte[] { 0, 16, 0, 1 })]
    [InlineData(new byte[] { 0, 0 })]
    [InlineData(new byte[] { 0, 0, 0, 9, 123 })]
    public async Task RejectsBadFrames(byte[] bytes) =>
        await Assert.ThrowsAsync<ProtocolFramingException>(() => TcpFrameCodec.ReadAsync(new MemoryStream(bytes)));
}
