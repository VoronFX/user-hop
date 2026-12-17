namespace UserHop;

// One square image in 32-bit BGRA with straight alpha, rows top to bottom.
internal sealed record IconImage(int Size, byte[] Bgra);

internal static class IconFile
{
    public static readonly int[] Sizes = [16, 24, 32, 48, 256];

    private const int HeaderSize = 6;
    private const int EntrySize = 16;
    private const int BitmapInfoHeaderSize = 40;

    // Fades out everything outside the inscribed circle, with a one-pixel soft edge.
    public static void ApplyCircleMask(IconImage image)
    {
        var radius = image.Size / 2.0;
        for (var y = 0; y < image.Size; y++)
        {
            for (var x = 0; x < image.Size; x++)
            {
                var dx = x + 0.5 - radius;
                var dy = y + 0.5 - radius;
                var coverage = Math.Clamp(radius - Math.Sqrt((dx * dx) + (dy * dy)) + 0.5, 0, 1);
                var alpha = (((y * image.Size) + x) * 4) + 3;
                image.Bgra[alpha] = (byte)Math.Round(image.Bgra[alpha] * coverage);
            }
        }
    }

    // Writes an .ico with one 32-bit DIB per image. The AND mask is left empty because the
    // alpha channel defines transparency.
    public static byte[] Write(IReadOnlyList<IconImage> images)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)images.Count);

        var offset = HeaderSize + (EntrySize * images.Count);
        foreach (var image in images)
        {
            var length = BitmapInfoHeaderSize + image.Bgra.Length + MaskLength(image.Size);
            var dimension = (byte)(image.Size >= 256 ? 0 : image.Size);
            writer.Write(dimension);
            writer.Write(dimension);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(length);
            writer.Write(offset);
            offset += length;
        }

        foreach (var image in images)
        {
            writer.Write(BitmapInfoHeaderSize);
            writer.Write(image.Size);
            writer.Write(image.Size * 2);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0);
            writer.Write(image.Bgra.Length + MaskLength(image.Size));
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);

            var stride = image.Size * 4;
            for (var y = image.Size - 1; y >= 0; y--)
            {
                writer.Write(image.Bgra, y * stride, stride);
            }

            writer.Write(new byte[MaskLength(image.Size)]);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static int MaskLength(int size) => (size + 31) / 32 * 4 * size;
}
