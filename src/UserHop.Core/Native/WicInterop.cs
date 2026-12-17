using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace UserHop.Native;

// Vtable layouts follow wincodec.h. Methods UserHop never calls are declared only to keep the
// slots in order and have placeholder signatures.

internal static class WicIds
{
    public static readonly Guid ImagingFactoryClass = new("317d06e8-5f24-433d-bdf7-79ce68d8abc2");
    public static readonly Guid ImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    public static readonly Guid PixelFormat32bppBgra = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");

    public const uint GenericRead = 0x80000000;
    public const int DecodeMetadataCacheOnDemand = 0;
    public const int InterpolationModeFant = 3;
    public const int DitherTypeNone = 0;
    public const int PaletteTypeCustom = 0;
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct WicRect(int X, int Y, int Width, int Height);

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70")]
internal partial interface IWICImagingFactory
{
    IWICBitmapDecoder CreateDecoderFromFilename(string fileName, nint vendor, uint desiredAccess, int metadataOptions);

    void CreateDecoderFromStream();

    void CreateDecoderFromFileHandle();

    void CreateComponentInfo();

    void CreateDecoder();

    void CreateEncoder();

    void CreatePalette();

    IWICFormatConverter CreateFormatConverter();

    IWICBitmapScaler CreateBitmapScaler();
}

[GeneratedComInterface]
[Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94")]
internal partial interface IWICBitmapSource
{
    void GetSize(out uint width, out uint height);

    void GetPixelFormat();

    void GetResolution();

    void CopyPalette();

    unsafe void CopyPixels(WicRect* rect, uint stride, uint bufferSize, byte* buffer);
}

[GeneratedComInterface]
[Guid("9edde9e7-8dee-47ea-99df-e6faf2ed44bf")]
internal partial interface IWICBitmapDecoder
{
    void QueryCapability();

    void Initialize();

    void GetContainerFormat();

    void GetDecoderInfo();

    void CopyPalette();

    void GetMetadataQueryReader();

    void GetPreview();

    void GetColorContexts();

    void GetThumbnail();

    void GetFrameCount();

    IWICBitmapSource GetFrame(uint index);
}

[GeneratedComInterface]
[Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94")]
internal partial interface IWICBitmapScaler : IWICBitmapSource
{
    void Initialize(IWICBitmapSource source, uint width, uint height, int interpolationMode);
}

[GeneratedComInterface]
[Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94")]
internal partial interface IWICFormatConverter : IWICBitmapSource
{
    void Initialize(IWICBitmapSource source, in Guid destinationFormat, int dither, nint palette, double alphaThresholdPercent, int paletteTranslate);
}
