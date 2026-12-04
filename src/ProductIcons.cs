using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace AISwitcher;

internal static class ProductIcons
{
    /// <summary>所有槽位图标都归一到这个画布上，保证卡片里的视觉大小一致。</summary>
    private const int Canvas = 96;

    /// <summary>字形类图标占画布的比例。</summary>
    private const float GlyphFill = 0.86f;

    /// <summary>整块底色的应用磁贴（如 Claude、Antigravity）缩得更小，避免看着比别家重。</summary>
    private const float TileFill = 0.78f;

    public static Bitmap Load(AppProfile app, string directory) => Load(app, directory, out _);

    /// <param name="generated">返回的字标是否由程序生成（生成的字标自带底色，深色主题下不该再垫底板）。</param>
    public static Bitmap Load(AppProfile app, string directory, out bool generated)
    {
        generated = false;
        string custom = IconPath(directory, app.Id);
        var bitmap = TryLoad(() => new Bitmap(custom), File.Exists(custom));
        if (bitmap != null) return Normalize(bitmap);
        if (app.Id == "muse")
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Edge", "User Data", "Default", "Web Applications", "_crx__" + Settings.MuseEdgeAppId, "Muse.ico");
            bitmap = TryLoad(() => { using var icon = new Icon(path, 256, 256); return icon.ToBitmap(); }, File.Exists(path));
            if (bitmap != null) return Normalize(bitmap);
        }

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"AISwitcher.Icons.{app.Id}.png");
        if (stream == null)
        {
            generated = true;
            return Monogram(app);
        }
        using var embedded = new Bitmap(stream);
        return Normalize(new Bitmap(embedded));
    }

    /// <summary>裁掉透明边距，再按内容比例缩放到统一画布，让每个图标的实际可见尺寸接近。</summary>
    public static Bitmap Normalize(Bitmap source)
    {
        var (bounds, opaqueRatio) = Content(source);
        if (bounds.Width < 2 || bounds.Height < 2) return source;
        float fill = opaqueRatio > 0.82f ? TileFill : GlyphFill;
        int target = (int)Math.Round(Canvas * fill);
        float scale = Math.Min((float)target / bounds.Width, (float)target / bounds.Height);
        int width = Math.Max(1, (int)Math.Round(bounds.Width * scale));
        int height = Math.Max(1, (int)Math.Round(bounds.Height * scale));
        var canvas = new Bitmap(Canvas, Canvas, PixelFormat.Format32bppArgb);
        try
        {
            using var g = Graphics.FromImage(canvas);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.DrawImage(source, new Rectangle((Canvas - width) / 2, (Canvas - height) / 2, width, height),
                bounds, GraphicsUnit.Pixel);
        }
        catch
        {
            canvas.Dispose();
            return source;
        }
        source.Dispose();
        return canvas;
    }

    /// <summary>图标是否为深色字标（深色主题下需要浅色底板才看得清）。</summary>
    public static bool IsDarkGlyph(Bitmap? icon)
    {
        if (icon == null) return false;
        int dark = 0, opaque = 0;
        for (int y = 0; y < icon.Height; y += 2)
        {
            for (int x = 0; x < icon.Width; x += 2)
            {
                Color pixel = icon.GetPixel(x, y);
                if (pixel.A < 40) continue;
                opaque++;
                double luminance = (0.2126 * pixel.R + 0.7152 * pixel.G + 0.0722 * pixel.B) / 255.0 * pixel.A / 255.0;
                if (luminance < 0.28) dark++;
            }
        }
        return opaque > 0 && dark > opaque * 0.55;
    }

    private static (Rectangle Bounds, float OpaqueRatio) Content(Bitmap source)
    {
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1, opaque = 0, solid = 0;
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                int alpha = source.GetPixel(x, y).A;
                if (alpha < 24) continue;
                opaque++;
                if (alpha > 200) solid++;
                if (x < left) left = x;
                if (x > right) right = x;
                if (y < top) top = y;
                if (y > bottom) bottom = y;
            }
        }
        if (right < left || bottom < top) return (Rectangle.Empty, 0f);
        var bounds = Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        float ratio = opaque == 0 ? 0f : (float)solid / ((bounds.Width) * (bounds.Height));
        return (bounds, ratio);
    }

    private static Bitmap? TryLoad(Func<Bitmap?> load, bool available = true)
    {
        if (!available) return null;
        try
        {
            using var image = load();
            return image == null ? null : new Bitmap(image);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
        {
            return null;
        }
    }

    public static Bitmap? FromWindow(WindowInfo window)
    {
        if (window.StillExists)
        {
            Native.SendMessageTimeout(window.Handle, 0x007F, new IntPtr(1), IntPtr.Zero, 2, 120, out var icon);
            if (icon == IntPtr.Zero) icon = Native.GetClassLongPtr(window.Handle, -14);
            if (icon != IntPtr.Zero)
            {
                var bitmap = TryLoad(() => Icon.FromHandle(icon).ToBitmap());
                if (bitmap != null) return bitmap;
            }
        }
        return TryLoad(() =>
        {
            using var icon = Icon.ExtractAssociatedIcon(window.Path);
            return icon?.ToBitmap();
        }, File.Exists(window.Path));
    }

    public static void Save(string directory, string id, Bitmap icon)
    {
        string path = IconPath(directory, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var normalized = Normalize(icon);
        normalized.Save(path, ImageFormat.Png);
    }

    /// <summary>首次见到某个槽位时，从窗口（优先）或可执行文件提取真实图标并缓存到配置目录。</summary>
    public static void Ensure(AppProfile app, WindowInfo? window, string directory)
    {
        string path = IconPath(directory, app.Id);
        if (File.Exists(path)) return;
        var bitmap = (window != null ? FromWindow(window) : null) ?? FromExecutable(app);
        if (bitmap == null) return;
        using (bitmap) Save(directory, app.Id, bitmap);
    }

    private static Bitmap? FromExecutable(AppProfile app) => TryLoad(() =>
    {
        using var icon = Icon.ExtractAssociatedIcon(app.Executable);
        return icon?.ToBitmap();
    }, app.Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(app.Executable));

    private static string IconPath(string directory, string id) => Path.Combine(directory, "icons", id + ".png");

    private static Bitmap Monogram(AppProfile app)
    {
        var image = new Bitmap(96, 96);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var accent = DockTheme.Accent(app);
        using var fill = new LinearGradientBrush(new Rectangle(4, 4, 88, 88),
            Color.FromArgb(190, accent), accent, 70f);
        g.FillEllipse(fill, 4, 4, 88, 88);
        string name = string.IsNullOrWhiteSpace(app.Name) ? "?" : app.Name.Trim();
        var mark = System.Globalization.StringInfo.GetNextTextElement(name).ToUpperInvariant();
        using var font = new Font(DockTheme.FontName, 42, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(mark, font, Brushes.White, new RectangleF(4, 3, 88, 88), format);
        return image;
    }
}
