using QRCoder;
using SkiaSharp;
using ZXing.SkiaSharp;

namespace Elino.Infrastructure.Networking;

/// <summary>Generates PNG QR codes for share links and decodes QR images from disk or memory.</summary>
public static class QrCodeService
{
    public static byte[] GeneratePngBytes(string payload, int pixelsPerModule = 10)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data);
        return png.GetGraphic(pixelsPerModule);
    }

    public static string? DecodeFromFile(string imagePath)
    {
        using var stream = File.OpenRead(imagePath);
        using var bitmap = SKBitmap.Decode(stream);
        if (bitmap is null) return null;

        var reader = new BarcodeReader
        {
            AutoRotate = true,
            Options = { TryHarder = true }
        };
        var result = reader.Decode(bitmap);
        return result?.Text;
    }

    public static string? DecodeFromBytes(byte[] imageBytes)
    {
        using var bitmap = SKBitmap.Decode(imageBytes);
        if (bitmap is null) return null;

        var reader = new BarcodeReader
        {
            AutoRotate = true,
            Options = { TryHarder = true }
        };
        return reader.Decode(bitmap)?.Text;
    }
}
