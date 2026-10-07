using System.Buffers.Binary;
using System.Runtime.Versioning;
using Auris.Service.Firmware;

namespace Auris.Service.Tests.Firmware;

[SupportedOSPlatform("windows8.0")]
public class PicobootDeviceTests
{
    private static byte[] Reply(params uint[] words)
    {
        var bytes = new byte[32];
        for (var i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), words[i]);
        }

        return bytes;
    }

    [Fact]
    public void ChipInfoMatchesWhatPicotoolPrintsForThePod()
    {
        // The real Pod's answer, 2026-10-07: picotool shows chipid 0x716f4da814d79f65, flash devinfo 0x0c00.
        var info = PicobootDevice.ParseChipInfo(Reply(5, 0x9, 0x0, 0x14d79f65, 0x716f4da8, 0x0c00));

        Assert.Equal(0x716f4da814d79f65UL, info.ChipId);
        Assert.Equal(16L * 1024 * 1024, info.FlashSizeBytes);
    }

    [Fact]
    public void NoDetectedFlashHasNoSize()
    {
        var info = PicobootDevice.ParseChipInfo(Reply(5, 0x9, 0x0, 0x1, 0x2, 0x0000));

        Assert.Null(info.FlashSizeBytes);
    }

    [Fact]
    public void AReplyWithoutBothFlagsIsAnError()
    {
        Assert.Throws<IOException>(() => PicobootDevice.ParseChipInfo(Reply(4, 0x1, 0x0, 0x1, 0x2)));
    }
}
