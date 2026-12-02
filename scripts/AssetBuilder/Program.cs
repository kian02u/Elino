using System.Text;
using SkiaSharp;
using Svg.Skia;

namespace AssetBuilder;

public static class Program
{
    public static int Main(string[] args)
    {
        var root = args.Length > 0 ? args[0] : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var assetsDir = Path.Combine(root, "src", "Elino.Desktop", "Assets");
        var installerAssetsDir = Path.Combine(root, "installer", "assets");
        Directory.CreateDirectory(installerAssetsDir);

        // 1. Multi-resolution main app icon (16, 24, 32, 48, 64, 128, 256)
        RenderSvgToIco(
            Path.Combine(assetsDir, "elino-logo.svg"),
            Path.Combine(assetsDir, "elino.ico"),
            [16, 24, 32, 48, 64, 128, 256]);

        // 2. Multi-resolution system tray state icons (16, 24, 32, 48)
        foreach (var state in new[] { "disconnected", "connecting", "connected", "error" })
        {
            RenderSvgToIco(
                Path.Combine(assetsDir, $"tray-{state}.svg"),
                Path.Combine(assetsDir, $"tray-{state}.ico"),
                [16, 24, 32, 48]);
        }

        // 3. Installer Branding 24-bit BMPs (164x314 sidebar & 55x58 small header)
        RenderInstallerSidebarBmp(
            Path.Combine(assetsDir, "elino-logo.svg"),
            Path.Combine(installerAssetsDir, "wizard-sidebar.bmp"),
            164, 314);

        RenderInstallerSmallBmp(
            Path.Combine(assetsDir, "elino-logo.svg"),
            Path.Combine(installerAssetsDir, "wizard-small.bmp"),
            55, 58);

        Console.WriteLine("Generated all Elino ICO and installer BMP assets successfully.");
        return 0;
    }

    private static void RenderSvgToIco(string svgPath, string icoPath, int[] sizes)
    {
        using var svg = new SKSvg();
        svg.Load(svgPath);
        var pic = svg.Picture ?? throw new InvalidOperationException($"Failed to load SVG: {svgPath}");
        var bounds = pic.CullRect;

        var pngBlobs = new List<(int Size, byte[] Bytes)>();
        foreach (var size in sizes)
        {
            using var bitmap = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Transparent);
            var scaleX = size / bounds.Width;
            var scaleY = size / bounds.Height;
            canvas.Scale(scaleX, scaleY);
            canvas.DrawPicture(pic);
            canvas.Flush();

            using var img = SKImage.FromBitmap(bitmap);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            pngBlobs.Add((size, data.ToArray()));
        }

        // Write standard PNG-compressed Windows Vista+ multi-res ICO
        using var fs = File.Create(icoPath);
        using var bw = new BinaryWriter(fs);
        bw.Write((ushort)0); // reserved
        bw.Write((ushort)1); // type = icon
        bw.Write((ushort)pngBlobs.Count);

        var offset = 6 + (16 * pngBlobs.Count);
        foreach (var (size, bytes) in pngBlobs)
        {
            bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)0); // color count
            bw.Write((byte)0); // reserved
            bw.Write((ushort)1); // planes
            bw.Write((ushort)32); // bpp
            bw.Write((uint)bytes.Length);
            bw.Write((uint)offset);
            offset += bytes.Length;
        }

        foreach (var (_, bytes) in pngBlobs)
        {
            bw.Write(bytes);
        }
    }

    private static void RenderInstallerSidebarBmp(string svgPath, string bmpPath, int w, int h)
    {
        using var svg = new SKSvg();
        svg.Load(svgPath);
        var pic = svg.Picture!;

        using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);

        using var gradPaint = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(w, h),
                [SKColor.Parse("#080D19"), SKColor.Parse("#101827"), SKColor.Parse("#172235")],
                null,
                SKShaderTileMode.Clamp)
        };
        canvas.DrawRect(0, 0, w, h, gradPaint);

        // Accent strip on left edge
        using var accentPaint = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(0, h),
                [SKColor.Parse("#00E5B0"), SKColor.Parse("#6366F1")],
                null,
                SKShaderTileMode.Clamp)
        };
        canvas.DrawRect(0, 0, 5, h, accentPaint);

        // Centered logo
        const float logoSize = 92f;
        canvas.Save();
        canvas.Translate((w - logoSize) / 2f, 56f);
        canvas.Scale(logoSize / pic.CullRect.Width, logoSize / pic.CullRect.Height);
        canvas.DrawPicture(pic);
        canvas.Restore();

        // Wordmark text
        using var titlePaint = new SKPaint
        {
            Color = SKColor.Parse("#F8FAFC"),
            IsAntialias = true
        };
        using var font = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 22f);
        canvas.DrawText("ELINO", w / 2f, 185f, SKTextAlign.Center, font, titlePaint);

        using var subPaint = new SKPaint
        {
            Color = SKColor.Parse("#94A3B8"),
            IsAntialias = true
        };
        using var subFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal), 10.5f);
        canvas.DrawText("Connect Beyond Limits.", w / 2f, 206f, SKTextAlign.Center, subFont, subPaint);

        Write24BitBmp(bitmap, bmpPath);
    }

    private static void RenderInstallerSmallBmp(string svgPath, string bmpPath, int w, int h)
    {
        using var svg = new SKSvg();
        svg.Load(svgPath);
        var pic = svg.Picture!;

        using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColor.Parse("#080D19"));

        var pad = 5f;
        var s = Math.Min(w, h) - pad * 2;
        canvas.Save();
        canvas.Translate((w - s) / 2f, (h - s) / 2f);
        canvas.Scale(s / pic.CullRect.Width, s / pic.CullRect.Height);
        canvas.DrawPicture(pic);
        canvas.Restore();

        Write24BitBmp(bitmap, bmpPath);
    }

    private static void Write24BitBmp(SKBitmap bitmap, string path)
    {
        var w = bitmap.Width;
        var h = bitmap.Height;
        var rowStride = ((w * 3) + 3) & ~3;
        var pixelDataSize = rowStride * h;
        var fileSize = 14 + 40 + pixelDataSize;

        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);

        // BITMAPFILEHEADER
        bw.Write((byte)'B');
        bw.Write((byte)'M');
        bw.Write(fileSize);
        bw.Write(0);
        bw.Write(54);

        // BITMAPINFOHEADER
        bw.Write(40);
        bw.Write(w);
        bw.Write(h);
        bw.Write((ushort)1);
        bw.Write((ushort)24);
        bw.Write(0);
        bw.Write(pixelDataSize);
        bw.Write(2835);
        bw.Write(2835);
        bw.Write(0);
        bw.Write(0);

        var row = new byte[rowStride];
        for (var y = h - 1; y >= 0; y--)
        {
            Array.Clear(row, 0, rowStride);
            for (var x = 0; x < w; x++)
            {
                var c = bitmap.GetPixel(x, y);
                row[x * 3 + 0] = c.Blue;
                row[x * 3 + 1] = c.Green;
                row[x * 3 + 2] = c.Red;
            }
            bw.Write(row);
        }
    }
}
