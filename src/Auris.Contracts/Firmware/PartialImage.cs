namespace Auris.Contracts.Firmware;

/// <summary>
/// An image linked at <see cref="PodFlashLayout.XipBase"/>, as far as it is known: a whole file, or the pages read so far
/// through a Pod's loader, where reading a whole slot would cost seconds (docs/service/23-pod-firmware-update.md §23.4).
/// <see cref="PicobinImage.ScanBinaryInfo"/> works on either.
/// </summary>
public sealed class PartialImage
{
    /// <summary>The unit pages are kept in: one flash page, the smallest read worth a loader round trip.</summary>
    public const int PageSize = 256;

    private readonly ReadOnlyMemory<byte> _whole;
    private readonly Dictionary<uint, byte[]>? _pages;

    private PartialImage(int length, ReadOnlyMemory<byte> whole, Dictionary<uint, byte[]>? pages)
    {
        Length = length;
        _whole = whole;
        _pages = pages;
    }

    public enum Read
    {
        Ok,

        /// <summary>The range lies (partly) outside the image: a pointer to RAM, or past its end. Not an error; skipped.</summary>
        OutOfImage,

        /// <summary>The range is inside the image but not read yet.</summary>
        Missing,
    }

    /// <summary>How many bytes the image may span: a whole image's length, or a slot's size.</summary>
    public int Length { get; }

    public static PartialImage Whole(ReadOnlyMemory<byte> image) => new(image.Length, image, null);

    /// <summary>An image of up to <paramref name="length"/> bytes with nothing read yet.</summary>
    public static PartialImage Empty(int length) => new(length, ReadOnlyMemory<byte>.Empty, []);

    /// <summary>Adds bytes read at <paramref name="offset"/> (page-aligned) from the image's start; a short last page is padded as erased flash.</summary>
    public void Add(uint offset, ReadOnlySpan<byte> bytes)
    {
        if (_pages is null)
        {
            throw new InvalidOperationException("A whole image has nothing to add.");
        }

        if (offset % PageSize != 0)
        {
            throw new ArgumentException("Pages are added from a page boundary.", nameof(offset));
        }

        for (var at = 0; at < bytes.Length; at += PageSize)
        {
            var page = new byte[PageSize];
            Array.Fill(page, (byte)0xFF);
            bytes[at..Math.Min(bytes.Length, at + PageSize)].CopyTo(page);
            _pages[offset + (uint)at] = page;
        }
    }

    /// <summary>Reads <paramref name="length"/> bytes at a runtime (XIP) address inside the image.</summary>
    public Read TryReadAddress(uint address, int length, out ReadOnlySpan<byte> bytes)
    {
        bytes = default;
        return address < PodFlashLayout.XipBase ? Read.OutOfImage : TryRead(address - PodFlashLayout.XipBase, length, out bytes);
    }

    /// <summary>Reads <paramref name="length"/> bytes at <paramref name="offset"/> from the image's start.</summary>
    public Read TryRead(uint offset, int length, out ReadOnlySpan<byte> bytes)
    {
        bytes = default;
        if (length < 0 || (ulong)offset + (ulong)length > (ulong)Length)
        {
            return Read.OutOfImage;
        }

        if (_pages is null)
        {
            bytes = _whole.Span.Slice((int)offset, length);
            return Read.Ok;
        }

        if (FirstMissingPage(offset, length) is not null)
        {
            return Read.Missing;
        }

        var first = offset / PageSize * PageSize;
        if (offset + (uint)length <= first + PageSize)
        {
            bytes = _pages[first].AsSpan((int)(offset - first), length);
            return Read.Ok;
        }

        // Spans pages: copied together, which happens only for a field straddling a page boundary.
        var joined = new byte[length];
        for (var done = 0; done < length;)
        {
            var at = offset + (uint)done;
            var page = at / PageSize * PageSize;
            var take = Math.Min(length - done, (int)(page + PageSize - at));
            _pages[page].AsSpan((int)(at - page), take).CopyTo(joined.AsSpan(done));
            done += take;
        }

        bytes = joined;
        return Read.Ok;
    }

    /// <summary>The offset of the first page of the range not read yet, or null when all of it is known.</summary>
    public uint? FirstMissingPage(uint offset, int length)
    {
        if (_pages is null)
        {
            return null;
        }

        var end = (ulong)offset + (ulong)Math.Max(length, 1);
        for (ulong page = offset / PageSize * PageSize; page < end; page += PageSize)
        {
            if (!_pages.ContainsKey((uint)page))
            {
                return (uint)page;
            }
        }

        return null;
    }
}
