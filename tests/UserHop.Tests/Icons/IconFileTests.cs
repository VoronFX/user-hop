using System.Buffers.Binary;

namespace UserHop.Tests;

public sealed class IconFileTests
{
    [Fact]
    public void WritesOne32BitImagePerSizeWithConsistentDirectory()
    {
        IconImage[] images = [new(16, Pixels(16, red: 200)), new(256, Pixels(256, red: 200))];

        var file = IconFile.Write(images);

        Assert.Equal(1, ReadUInt16(file, 2));
        Assert.Equal(2, ReadUInt16(file, 4));
        for (var i = 0; i < images.Length; i++)
        {
            var entry = 6 + (i * 16);
            var size = images[i].Size;
            Assert.Equal(size == 256 ? 0 : size, file[entry]);
            Assert.Equal(32, ReadUInt16(file, entry + 6));

            var length = ReadInt32(file, entry + 8);
            var offset = ReadInt32(file, entry + 12);
            Assert.Equal(40 + (size * size * 4) + ((size + 31) / 32 * 4 * size), length);
            Assert.Equal(size, ReadInt32(file, offset + 4));
            Assert.Equal(size * 2, ReadInt32(file, offset + 8));
        }

        var last = 6 + 16;
        Assert.Equal(file.Length, ReadInt32(file, last + 12) + ReadInt32(file, last + 8));
    }

    [Fact]
    public void StoresRowsBottomUp()
    {
        var pixels = new byte[2 * 2 * 4];
        pixels[0] = 1;
        pixels[8] = 2;

        var file = IconFile.Write([new IconImage(2, pixels)]);

        var data = ReadInt32(file, 6 + 12) + 40;
        Assert.Equal(2, file[data]);
        Assert.Equal(1, file[data + 8]);
    }

    [Fact]
    public void CircleMaskKeepsTheCenterAndClearsTheCorners()
    {
        var image = new IconImage(32, Pixels(32, red: 200));

        IconFile.ApplyCircleMask(image);

        Assert.Equal(0, Alpha(image, 0, 0));
        Assert.Equal(0, Alpha(image, 31, 31));
        Assert.Equal(255, Alpha(image, 16, 16));
        Assert.Equal(255, Alpha(image, 16, 1));
        Assert.Equal(200, image.Bgra[2]);
    }

    private static byte[] Pixels(int size, byte red)
    {
        var pixels = new byte[size * size * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i + 2] = red;
            pixels[i + 3] = 255;
        }

        return pixels;
    }

    private static byte Alpha(IconImage image, int x, int y) => image.Bgra[(((y * image.Size) + x) * 4) + 3];

    private static int ReadUInt16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));

    private static int ReadInt32(byte[] data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
}
