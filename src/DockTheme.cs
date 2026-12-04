using System.Drawing.Drawing2D;

namespace AISwitcher;

internal static class DockTheme
{
    public static readonly Color Fog = Color.FromArgb(236, 240, 247);
    public static readonly Color Ink = Color.FromArgb(35, 49, 67);
    public static readonly Color Muted = Color.FromArgb(100, 115, 135);
    public static readonly Color Blue = Color.FromArgb(53, 108, 207);
    public static readonly Color Green = Color.FromArgb(13, 142, 99);
    public static readonly Color Amber = Color.FromArgb(170, 106, 16);
    public const string FontName = "Microsoft YaHei UI";

    public static (Color Glow, Color Ink, Color Tint) ActivityColors(ActivityState state) => state switch
    {
        ActivityState.Working => (Color.FromArgb(61, 144, 237), Blue, Color.FromArgb(244, 249, 255)),
        ActivityState.Waiting => (Color.FromArgb(213, 141, 23), Amber, Color.FromArgb(255, 249, 238)),
        ActivityState.Failed => (Color.FromArgb(220, 65, 72), Color.FromArgb(190, 51, 55), Color.FromArgb(255, 246, 247)),
        ActivityState.CompletedUnread => (Color.FromArgb(22, 166, 111), Green, Color.FromArgb(242, 252, 247)),
        _ => default
    };

    public static void DrawGlow(Graphics graphics, RectangleF card, float radius, Color color, float pulse)
    {
        float reach = 4.1f + pulse * 0.4f;
        float strength = 0.83f + pulse * 0.47f;
        ReadOnlySpan<int> alphas = [10, 27, 42, 66];
        for (int layer = 0; layer < alphas.Length; layer++)
        {
            float spread = reach * (alphas.Length - layer) / alphas.Length;
            int alpha = (int)Math.Round(alphas[layer] * strength);
            Fill(graphics, RectangleF.Inflate(card, spread, spread), radius + spread, Color.FromArgb(alpha, color));
        }
    }

    public static Color Accent(AppProfile app) => TryColor(app.ThemeColor, out var color) ? color : app.Id switch
    {
        "antigravity" => Color.FromArgb(78, 119, 235),
        "codex" => Color.FromArgb(49, 64, 89),
        "muse" => Color.FromArgb(34, 123, 202),
        "claude" => Color.FromArgb(207, 114, 81),
        "deepseek" => Color.FromArgb(78, 100, 230),
        "workbuddy" => Color.FromArgb(20, 150, 120),
        "qoder" => Color.FromArgb(52, 120, 210),
        _ => Blue
    };

    public static bool TryColor(string? value, out Color color)
    {
        color = Color.Empty;
        if (value is not { Length: 7 } || value[0] != '#'
            || !int.TryParse(value.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out int rgb)) return false;
        color = Color.FromArgb(255, Color.FromArgb(rgb));
        return true;
    }

    public static GraphicsPath Rounded(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Fill(Graphics g, RectangleF rect, float radius, Color color)
    {
        using var path = Rounded(rect, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }
}
