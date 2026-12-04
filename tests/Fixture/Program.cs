using AISwitcher;
using System.Text;
using System.Text.Json;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args[0] == "profiles") return CheckProfiles(args[1]);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        if (args[0] == "core") return CoreChecks.Run(args[1], args[2], args.Length > 3 ? args[3] : null);
        bool ai = args[0] == "ai";
        var forms = new List<Form>();
        var names = ai ? new[] { "AI Switcher Fixture A", "AI Switcher Fixture B", "AI Switcher Fixture C", "AI Switcher Fixture D", "AI Switcher Fixture E" } : new[] { "AI Switcher Work Fixture" };
        for (int i = 0; i < names.Length; i++)
        {
            var form = new ActivityFixtureForm
            {
                Text = names[i], StartPosition = FormStartPosition.Manual,
                Location = new Point(160 + i * 120, 180 + i * 90), Size = new Size(820, 600),
                BackColor = Color.FromArgb(241, 245, 249), Font = new Font("Microsoft YaHei UI", 15),
                ShowInTaskbar = true
            };
            form.Controls.Add(new Label { Text = ai ? "专用 AI 测试窗口\n用于检查定位、最小化恢复和放大还原" : "专用工作测试窗口\n用于检查返回工作焦点", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });
            form.Show(); forms.Add(form);
        }
        var states = forms.Select(f => new { f.Text, Handle = f.Handle.ToInt64(), f.Bounds }).ToList();
        File.WriteAllText(args[1], JsonSerializer.Serialize(states), new UTF8Encoding(false));
        using var context = new ApplicationContext();
        foreach (var form in forms) form.FormClosed += (_, _) => { if (forms.All(f => f.IsDisposed)) context.ExitThread(); };
        Application.Run(context);
        return 0;
    }

    private static int CheckProfiles(string output)
    {
        var apps = Settings.Defaults();
        var muse = apps.Single(a => a.Id == "muse");
        var chatGpt = apps.Single(a => a.Id == "codex");
        var edge = new WindowInfo(IntPtr.Zero, 1, "msedge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "", "Muse", "");
        var chat = new WindowInfo(IntPtr.Zero, 2, "ChatGPT", @"C:\Program Files\WindowsApps\OpenAI.ChatGPT_1\ChatGPT.exe", "", "ChatGPT", "");
        (bool Passed, string Description)[] results =
        [
            (!AppResolver.Matches(muse, edge), "Rejects an ordinary Edge window titled Muse"),
            (!AppResolver.Matches(muse, edge with { WindowAppId = "MSEdge._crx_other" }), "Rejects an unrelated Edge PWA"),
            (AppResolver.Matches(muse, edge with { WindowAppId = Settings.MuseAppId }), "Matches Muse's window AppUserModelId"),
            (AppResolver.Matches(muse, edge with { WindowAppId = "MSEdge._crx_" + Settings.MuseEdgeAppId }), "Matches Muse's Edge app ID"),
            (!AppResolver.Matches(chatGpt, chat), "Rejects an older ChatGPT package"),
            (AppResolver.Matches(chatGpt, chat with { AppId = chatGpt.AppUserModelId }), "Matches the ChatGPT slot package AppUserModelId"),
            (AppResolver.Matches(chatGpt, chat with { Path = @"C:\Program Files\WindowsApps\OpenAI.Codex_1\app\ChatGPT.exe" }), "Matches the ChatGPT slot package path when the AppUserModelId is absent")
        ];
        File.WriteAllText(output, JsonSerializer.Serialize(results.Select(result => new { result.Passed, result.Description })), new UTF8Encoding(false));
        return results.All(result => result.Passed) ? 0 : 1;
    }
}

internal sealed class ActivityFixtureForm : Form
{
    private readonly Button _send = new() { Text = "Send message", AccessibleName = "Send message", Enabled = false, Dock = DockStyle.Bottom, Height = 38 };
    private readonly Button _stop = new() { Text = "Stop generating", AccessibleName = "Stop generating", Dock = DockStyle.Bottom, Height = 38, Visible = false };
    private readonly Button _allow = new() { Text = "Allow once", AccessibleName = "Allow once", Dock = DockStyle.Bottom, Height = 38, Visible = false };
    public ActivityFixtureForm()
    {
        Controls.Add(_send); Controls.Add(_stop); Controls.Add(_allow);
        Controls.Add(new Button { Text = "Stop recording", AccessibleName = "Stop recording", Dock = DockStyle.Top, Height = 38 });
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x8108)
        {
            int phase = m.WParam.ToInt32();
            _stop.Visible = phase is 1 or 2 or 3;
            _stop.Enabled = phase != 3;
            _send.Visible = phase is 0 or 3;
            _allow.Visible = phase == 2;
            return;
        }
        base.WndProc(ref m);
    }
}
