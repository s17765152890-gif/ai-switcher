using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace AISwitcher;

internal static class ProductIcons
{
    public static Bitmap Load(AppProfile app, string directory)
    {
        string custom = IconPath(directory, app.Id);
        var bitmap = TryLoad(() => new Bitmap(custom), File.Exists(custom));
        if (bitmap != null) return bitmap;
        if (app.Id == "muse")
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Edge", "User Data", "Default", "Web Applications", "_crx__" + Settings.MuseEdgeAppId, "Muse.ico");
            bitmap = TryLoad(() => { using var icon = new Icon(path, 256, 256); return icon.ToBitmap(); }, File.Exists(path));
            if (bitmap != null) return bitmap;
        }

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"AISwitcher.Icons.{app.Id}.png");
        if (stream == null) return Monogram(app);
        using var embedded = new Bitmap(stream);
        return (Bitmap)embedded.Clone();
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
        icon.Save(path, ImageFormat.Png);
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
