using UserHop.Native;

namespace UserHop;

internal static unsafe class IconRenderer
{
    // Turns a picture into a round, multi-size icon, using Windows Imaging Component to decode
    // and scale it.
    public static byte[] FromImageFile(string path)
    {
        var factory = ComObjects.Create<IWICImagingFactory>(WicIds.ImagingFactoryClass, WicIds.ImagingFactory);
        var frame = factory.CreateDecoderFromFilename(path, 0, WicIds.GenericRead, WicIds.DecodeMetadataCacheOnDemand).GetFrame(0);
        frame.GetSize(out var width, out var height);

        var images = IconFile.Sizes.Select(size => Render(factory, frame, width, height, size)).ToList();
        foreach (var image in images)
        {
            IconFile.ApplyCircleMask(image);
        }

        return IconFile.Write(images);
    }

    // Scales so the shorter side matches the icon size, then takes the center square.
    private static IconImage Render(IWICImagingFactory factory, IWICBitmapSource source, uint width, uint height, int size)
    {
        var scale = (double)size / Math.Min(width, height);
        var scaledWidth = Math.Max((uint)size, (uint)Math.Round(width * scale));
        var scaledHeight = Math.Max((uint)size, (uint)Math.Round(height * scale));

        var scaler = factory.CreateBitmapScaler();
        scaler.Initialize(source, scaledWidth, scaledHeight, WicIds.InterpolationModeFant);
        var converter = factory.CreateFormatConverter();
        converter.Initialize(scaler, WicIds.PixelFormat32bppBgra, WicIds.DitherTypeNone, 0, 0, WicIds.PaletteTypeCustom);

        var pixels = new byte[size * size * 4];
        var rect = new WicRect((int)(scaledWidth - size) / 2, (int)(scaledHeight - size) / 2, size, size);
        fixed (byte* buffer = pixels)
        {
            converter.CopyPixels(&rect, (uint)(size * 4), (uint)pixels.Length, buffer);
        }

        return new IconImage(size, pixels);
    }
}
