using System.Security.Cryptography;
using System.Text;
using Auris.Nexus.Firmware;

namespace Auris.Nexus.Tests.Firmware;

/// <summary>src/Auris.Nexus/CLAUDE.md §11: a downloaded image is checked against the release's published checksums.</summary>
public class FirmwareStagingTests
{
    [Fact]
    public void TheExpectedHash_IsReadFromTheSha256sumFormat()
    {
        const string sums = "ABCDEF0123  Auris.Pod-0.6.0-beta.1.uf2\n0011  other.zip\n";

        Assert.Equal("abcdef0123", FirmwareStaging.ExpectedHash(sums, "Auris.Pod-0.6.0-beta.1.uf2"));
        Assert.Equal("0011", FirmwareStaging.ExpectedHash(sums, "other.zip"));
        Assert.Null(FirmwareStaging.ExpectedHash(sums, "missing.uf2"));
    }

    [Fact]
    public void ABinaryModeMarker_IsAccepted() =>
        Assert.Equal("aa", FirmwareStaging.ExpectedHash("aa *image.uf2\r\n", "image.uf2"));

    [Fact]
    public async Task AMatchingFile_Verifies_AndAChangedOneDoesNot()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, Encoding.ASCII.GetBytes("firmware"));
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes("firmware")));

            await FirmwareStaging.VerifyAsync(path, $"{hash}  image.uf2\n", "image.uf2");

            await File.WriteAllBytesAsync(path, Encoding.ASCII.GetBytes("tampered"));
            await Assert.ThrowsAsync<FirmwareChecksumException>(() => FirmwareStaging.VerifyAsync(path, $"{hash}  image.uf2\n", "image.uf2"));
            await Assert.ThrowsAsync<FirmwareChecksumException>(() => FirmwareStaging.VerifyAsync(path, $"{hash}  other.uf2\n", "image.uf2"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheFolder_IsInsideTheServicesDataDirectory() =>
        Assert.Equal(Path.Combine(@"C:\ProgramData\Auris", "firmware"), FirmwareStaging.Folder(@"C:\ProgramData\Auris"));

    [Fact]
    public void StagedNames_AreUnique_AndShareOneStem()
    {
        var (partial, image) = FirmwareStaging.NewPaths(@"C:\staging");
        var (otherPartial, _) = FirmwareStaging.NewPaths(@"C:\staging");

        Assert.Equal(@"C:\staging", Path.GetDirectoryName(image));
        Assert.Equal(".part", Path.GetExtension(partial));
        Assert.Equal(".uf2", Path.GetExtension(image));
        Assert.Equal(Path.GetFileNameWithoutExtension(partial), Path.GetFileNameWithoutExtension(image));
        Assert.NotEqual(partial, otherPartial);
    }

    [Fact]
    public void TheSweep_RemovesLeftovers_AndSkipsAFileItCannotDelete()
    {
        var folder = Directory.CreateTempSubdirectory("auris-staging-").FullName;
        try
        {
            var (partial, image) = FirmwareStaging.NewPaths(folder);
            File.WriteAllText(partial, "interrupted");
            File.WriteAllText(image, "left behind");
            var locked = Path.Combine(folder, "in-use.uf2");

            using (File.Open(locked, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Equal(2, FirmwareStaging.Sweep(folder));
            }

            Assert.Equal([locked], Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
