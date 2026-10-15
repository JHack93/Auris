using Auris.Contracts.DebugBridge;
using Auris.Contracts.Protocol;

namespace Auris.Service.Tests.Protocol;

/// <summary>docs/service/09-debug-bridge.md §9 — the shared identity check and the debug-bridge preamble.</summary>
public class PodIdentityTests
{
    private static PodIdentity Auris(string serial) => new(PodIdentityPolicy.VendorId, PodIdentityPolicy.ProductId, serial);

    [Fact]
    public void Policy_AcceptsOnlyAurisVidPid_WithAUsableSerial()
    {
        Assert.True(PodIdentityPolicy.IsAurisPod(Auris("POD-1"), out _));
        Assert.False(PodIdentityPolicy.IsAurisPod(Auris("POD-1") with { VendorId = 0x046D }, out var vendor));
        Assert.Contains("VID", vendor);
        Assert.False(PodIdentityPolicy.IsAurisPod(Auris("POD-1") with { ProductId = 0xBEEF }, out _));
        Assert.False(PodIdentityPolicy.IsAurisPod(Auris(""), out _));
        Assert.False(PodIdentityPolicy.IsAurisPod(Auris("bad\nserial"), out _));
        Assert.False(PodIdentityPolicy.IsAurisPod(Auris(new string('x', PodIdentityPolicy.MaxSerialLength + 1)), out _));
    }

    [Fact]
    public void Preamble_RoundTrips()
    {
        var identity = new PodIdentity(0x1209, 0x0001, "VPOD-ÄÖ-42");
        var bytes = DebugBridgeProtocol.EncodePreamble(identity);

        Assert.Equal(new byte[] { 0x09, 0x12, 0x01, 0x00 }, bytes[..4]);
        Assert.True(DebugBridgeProtocol.TryDecodePreamble(bytes, out var decoded));
        Assert.Equal(identity, decoded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preamble_CarriesTheDataPipeFlag(bool withDataPipe)
    {
        var identity = Auris("VPOD-1");
        var bytes = DebugBridgeProtocol.EncodePreamble(identity, withDataPipe);

        Assert.True(DebugBridgeProtocol.TryDecodePreamble(bytes, out var decoded, out var flagged));
        Assert.Equal(identity, decoded);
        Assert.Equal(withDataPipe, flagged);
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0x09, 0x12, 0x01, 0x00 })]                   // no length byte
    [InlineData(new byte[] { 0x09, 0x12, 0x01, 0x00, 0x03, 0x41, 0x42 })] // declares 3 serial bytes, carries 2
    [InlineData(new byte[] { 0x09, 0x12, 0x01, 0x00, 0x01, 0x41, 0x01, 0x42 })] // trailing garbage past the flags
    [InlineData(new byte[] { 0x09, 0x12, 0x01, 0x00, 0x01, 0xFF })]       // invalid UTF-8
    public void Preamble_RejectsMalformedMessages(byte[] message) =>
        Assert.False(DebugBridgeProtocol.TryDecodePreamble(message, out _));

    [Fact]
    public void DebugPipeName_IsDerivedFromTheCommandPipe() =>
        Assert.Equal("Auris.Service.Dev.VirtualPod", DebugBridgeProtocol.PipeNameFor("Auris.Service.Dev"));
}
