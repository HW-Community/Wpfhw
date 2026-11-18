using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace wpfhw.Services;

/// <summary>
/// 玩家头像：正版从 Mojang 官方皮肤纹理裁剪头部，离线使用经典的史蒂夫头像。
/// 都输出位图，不使用 SVG。
/// </summary>
public static class SkinAvatar
{
    private static BitmapSource? _steve;

    public static BitmapSource Steve => _steve ??= CreateSteve();

    /// <summary>从官方皮肤 PNG 裁出 8x8 头部，并叠加帽子层。</summary>
    public static ImageSource? FromSkinFile(string path)
    {
        try
        {
            var skin = new BitmapImage();
            skin.BeginInit();
            skin.CacheOption = BitmapCacheOption.OnLoad;
            skin.UriSource = new Uri(path, UriKind.Absolute);
            skin.EndInit();
            skin.Freeze();

            if (skin.PixelWidth < 64 || skin.PixelHeight < 32)
                return null;

            var group = new DrawingGroup();
            var head = new CroppedBitmap(skin, new Int32Rect(8, 8, 8, 8));
            head.Freeze();
            group.Children.Add(new ImageDrawing(head, new Rect(0, 0, 8, 8)));

            // 64x64 皮肤在 (40,8) 有帽子/外层，叠上去更接近游戏内头像。
            if (skin.PixelHeight >= 64)
            {
                var overlay = new CroppedBitmap(skin, new Int32Rect(40, 8, 8, 8));
                overlay.Freeze();
                group.Children.Add(new ImageDrawing(overlay, new Rect(0, 0, 8, 8)));
            }

            var image = new DrawingImage(group);
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource CreateSteve()
    {
        // 16x16 的史蒂夫头像：比 8x8 多一点五官和明暗，放大后不至于糊成一团。
        string[] rows =
        {
            "HHHHHHHHHHHHHHHH",
            "HHHHHHHHHHHHHHHH",
            "HHHHHHHHHHHHHHHH",
            "HHHHHHHHHHHHHHHH",
            "HSSSSSSSSSSSSSSH",
            "HSSSSSSSSSSSSSSH",
            "HSSSSSSSSSSSSSSH",
            "HSSSSSSSSSSSSSSH",
            "HSWWBBSSSSBBWWSH",
            "HSWWBBSSSSBBWWSH",
            "HSSSSSNNSSSSSSSH",
            "HSSSSSNNSSSSSSSH",
            "HSSSMMMMMMMMSSSH",
            "HSSSMMMMMMMMSSSH",
            "HSSSSSSSSSSSSSSH",
            "HHSSSSSSSSSSSsHH"
        };

        var colors = new Dictionary<char, uint>
        {
            ['H'] = Bgra(58, 41, 26),
            ['h'] = Bgra(76, 56, 35),
            ['S'] = Bgra(199, 154, 107),
            ['s'] = Bgra(176, 124, 79),
            ['W'] = Bgra(244, 244, 244),
            ['B'] = Bgra(59, 59, 143),
            ['N'] = Bgra(154, 104, 68),
            ['M'] = Bgra(110, 74, 48)
        };

        const int size = 16;
        var pixels = new uint[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
                pixels[y * size + x] = colors[rows[y][x]];
        }

        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32,
            null, pixels, size * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static uint Bgra(byte r, byte g, byte b)
        => 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b;
}
