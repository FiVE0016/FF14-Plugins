using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace LocalToolkit;

internal sealed partial class PluginIconCache
{
    // 少数已安装插件附带印刷尺寸的 PNG。仅放行有界本地原图，在内存中制成安装器支持的缩略图。
    internal static bool AcceptsLocalPng(byte[] data) =>
        data.Length <= MaxIconBytes && IsSquarePng(data, 2048);

    internal Task<OwnedIcon> DecodeLocal(byte[] data, string name, CancellationToken token)
        => Decode(PrepareLocalPng(data, token), name, token);

    internal static byte[] PrepareLocalPng(byte[] data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!AcceptsLocalPng(data))
            throw new InvalidDataException("本地图标须为 4 MiB 以内、边长不超过 2048 的正方形 PNG");
        if (IsPng(data)) return data;
        if (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8, 4)) != 13)
            throw new InvalidDataException("本地 PNG 头无效");

        using var input = new MemoryStream(data, writable: false);
        using var image = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
        if (image.RawFormat.Guid != ImageFormat.Png.Guid || image.Width != image.Height ||
            image.Width != BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4)))
            throw new InvalidDataException("本地 PNG 尺寸校验失败");
        token.ThrowIfCancellationRequested();
        using var thumbnail = new Bitmap(512, 512, PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(thumbnail))
        using (var attributes = new ImageAttributes())
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(image, new Rectangle(0, 0, 512, 512), 0, 0, image.Width, image.Height,
                GraphicsUnit.Pixel, attributes);
        }
        token.ThrowIfCancellationRequested();
        using var output = new MemoryStream();
        thumbnail.Save(output, ImageFormat.Png);
        return output.ToArray();
    }
}
