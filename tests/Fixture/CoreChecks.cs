using AISwitcher;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Interop;
using System.Windows.Threading;
using Rect = System.Windows.Rect;
using Wpf = System.Windows.Controls;

internal sealed class CoreChecks
{
    private readonly List<(bool Passed, string Description)> _results = [];

    public static int Run(string output, string directory, string? preview)
    {
        var test = new CoreChecks();
        test.CheckConfiguration(directory);
        test.CheckActivity();
        test.CheckUiActivity();
        test.CheckAntigravityActivity(directory);
        test.CheckFailureProbe();
        test.CheckGeometry();
        test.CheckSplitMonitors();
        test.CheckDelivery();
        test.CheckDialogs();
        test.CheckHoverTip();
        test.CheckPlacement();
        test.CheckRendering(directory, preview);
        File.WriteAllText(output, JsonSerializer.Serialize(test._results.Select(row => new { row.Passed, row.Description })));
        return test._results.All(row => row.Passed) ? 0 : 1;
    }

    private void Check(bool passed, string description) => _results.Add((passed, description));

    private void CheckConfiguration(string directory)
    {
        var store = new SettingsStore(directory);
        var defaults = Settings.Defaults();
        store.Save(new Settings
        {
            Version = 1, Apps = new[] { "chatgpt", "claude", "workbuddy", "deepseek" }.Select(id => new AppProfile { Id = id }).ToList(), MonitorDevice = "test-monitor",
            AiHeightPercent = 60, EnableMacroKeys = true, UseShiftModifier = true
        });
        var migrated = store.Load();
        Check(migrated.Version == 2 && migrated.Apps.Select(app => app.Id).SequenceEqual(defaults.Select(app => app.Id)),
            "Migrates exactly four v1 slots to the current five slots");
        Check(migrated.MonitorDevice == "test-monitor" && migrated.AiHeightPercent == 60 && migrated.EnableMacroKeys
            && migrated.UseShiftModifier && migrated.Apps[3].AppUserModelId == "electron.app.Claude",
            "Migration retains preferences and installs the current Claude launch target");

        var chatGpt = defaults.Single(app => app.Id == "codex");
        Check(chatGpt.Name == "ChatGPT" && chatGpt.ProcessName == "ChatGPT"
            && chatGpt.AppUserModelId == "OpenAI.Codex_2p2nqsd0c76g0!App" && migrated.Apps[1].Name == "ChatGPT",
            "The ChatGPT slot keeps its original identity and launch target");
        var oldCodex = chatGpt.Copy();
        oldCodex.Name = "Codex";
        var otherCodex = new AppProfile { Id = "other-codex", Name = "Codex" };
        store.Save(migrated.WithSlots([otherCodex, oldCodex, defaults[2]]));
        var renamed = store.Load();
        Check(renamed.Apps.Select(app => app.Name).SequenceEqual(["Codex", "ChatGPT", "Muse"])
            && renamed.Apps[1].Id == "codex" && renamed.Apps[1].AppUserModelId == oldCodex.AppUserModelId
            && renamed.Apps[1].ProcessName == oldCodex.ProcessName,
            "Loading settings renames only the old default display name in the codex slot");
        oldCodex.Name = "我的 Codex";
        store.Save(migrated.WithSlots([otherCodex, oldCodex]));
        Check(store.Load().Apps.Select(app => app.Name).SequenceEqual(["Codex", "我的 Codex"]),
            "Loading settings preserves custom names in the codex slot");

        var custom = new AppProfile { Id = "new-ai", Name = "自定义", ProcessName = "fixture", ThemeColor = "#365DB8" };
        store.Save(migrated.WithSlots([defaults[4], custom, defaults[1]]));
        var loaded = store.Load();
        Check(loaded.Apps.Select(app => app.Id).SequenceEqual(["deepseek", "new-ai", "codex"])
            && loaded.Apps[1].Name == custom.Name && loaded.Apps[1].ThemeColor == custom.ThemeColor,
            "Persists additions, removals, names, colors and slot ordering in UTF-8");
        Check(migrated.Apps.Count == 5 && AISwitcher.Program.CommandIndex("new-ai", loaded.Apps) == 1
            && AISwitcher.Program.CommandIndex("1", loaded.Apps) == 0, "Custom slot commands use the saved order");
        var customFour = new Settings { Version = 1, Apps = [custom, .. defaults.Skip(2)] };
        customFour.Validate();
        var customLegacy = new Settings { Version = 1, Apps = [custom] };
        customLegacy.Validate();
        Check(customFour.Version == 2 && customFour.Apps.Count == 4 && customFour.Apps[0].Id == custom.Id
            && customLegacy.Version == 2 && customLegacy.Apps.Single().Id == custom.Id,
            "Version one custom settings with one or four slots are upgraded in place");
        Check(loaded.WithSlots([]).Apps.Count == 1 && loaded.WithSlots(Enumerable.Range(1, 12)
            .Select(index => new AppProfile { Id = "slot" + index }).ToList()).Apps.Count == 9,
            "Slot settings enforce the one-to-nine range");
        Check(!Settings.ValidId(@"..\elsewhere") && !Settings.ValidId("CON"), "Slot IDs are safe icon filenames");
        var standard = DockShortcut.ForSlots(5).ToArray();
        Check(standard.Length == 10 && standard[5] == new DockShortcut(Keys.D6, (int)DockAction.Return, 5)
            && standard[8] == new DockShortcut(Keys.D9, (int)DockAction.Reset, 8),
            "Five slots preserve the legacy number and macro layout");
        var full = DockShortcut.ForSlots(9).ToArray();
        Check(full.Take(9).Last().Key == Keys.D9 && full[9].Key == Keys.W && full[12].Key == Keys.R
            && full.Skip(9).All(shortcut => shortcut.MacroIndex == null) && full.Last().Key == Keys.H,
            "Nine slots retain all actions without overlapping digits or adding macro keys");
    }

    private void CheckActivity()
    {
        var tracker = new ActivityTracker();
        var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        ActivityReading Reading(ActivityState state, int second = 0, long window = 41) =>
            new(state, "fixture", "", time.AddSeconds(second), window, 5);
        tracker.Update(Reading(ActivityState.Working), false);
        tracker.Update(Reading(ActivityState.Working, 30), false);
        Check(tracker.WorkingSince == time && tracker.Caption(time.AddSeconds(42)) == "工作中 0:42"
            && tracker.Caption(time.AddSeconds(60)) == "工作中 1m00s" && tracker.Caption(time.AddSeconds(135)) == "工作中 2m15s",
            "Elapsed time starts once and formats both minute ranges");
        tracker.Update(Reading(ActivityState.Unknown, 50), false);
        tracker.Update(Reading(ActivityState.Working, 51), false);
        Check(tracker.WorkingSince == time, "A transient accessibility miss preserves the active run start");
        Check(tracker.Update(Reading(ActivityState.Idle, 135), false) && tracker.State == ActivityState.CompletedUnread
            && tracker.Caption(time) == "已完成" && !tracker.Update(Reading(ActivityState.Idle, 136), false),
            "Background completion becomes unread and triggers a single notification");
        tracker.Visit();
        Check(tracker.State == ActivityState.Idle && tracker.Caption(time).Length == 0, "Visiting clears the unread marker and caption");
        tracker.Update(Reading(ActivityState.Working, 140), true);
        Check(!tracker.Update(Reading(ActivityState.Idle, 145), true) && tracker.State == ActivityState.Idle,
            "Foreground completion stays idle");
        tracker.Update(Reading(ActivityState.Working, 150), false);
        Check(tracker.Update(Reading(ActivityState.Waiting, 151), false) && !tracker.Update(Reading(ActivityState.Waiting, 152), false)
            && tracker.Caption(time) == "待确认" && tracker.WorkingSince == null, "Waiting has its own caption and one notification");
        tracker.Update(Reading(ActivityState.Working, 153), false);
        Check(tracker.WorkingSince == time.AddSeconds(153) && !tracker.Update(Reading(ActivityState.Idle, 154, 42), false)
            && tracker.State == ActivityState.Idle, "New runs restart the clock and a successor window inherits no unread marker");
        tracker.Update(Reading(ActivityState.Working, 155, 42), false);
        Check(tracker.Update(Reading(ActivityState.Failed, 156, 42), false) && tracker.State == ActivityState.Failed
            && tracker.Caption(time) == "失败" && tracker.WorkingSince == null
            && !tracker.Update(Reading(ActivityState.Failed, 157, 42), false),
            "A failed run stops its clock and notifies exactly once");
        tracker.Update(Reading(ActivityState.Unknown, 158, 42), false);
        Check(tracker.State == ActivityState.Failed && !tracker.Update(Reading(ActivityState.Idle, 159, 42), false)
            && tracker.State == ActivityState.Failed, "A failure stays unread across transient and idle readings");
        tracker.Visit();
        Check(tracker.State == ActivityState.Idle && tracker.Caption(time) == "", "Visiting clears a failed card");
        Check(tracker.Update(Reading(ActivityState.Failed, 160, 42), true) && tracker.State == ActivityState.Failed
            && !tracker.Update(Reading(ActivityState.Failed, 161, 42), true) && tracker.State == ActivityState.Failed,
            "A direct failure in the current window stays visible and notifies once");
        tracker.Visit();
        Check(!tracker.Update(Reading(ActivityState.Failed, 162, 42), false) && tracker.State == ActivityState.Idle,
            "A visited error still on screen does not become unread again");
        tracker.Update(Reading(ActivityState.Working, 163, 42), false);
        tracker.Update(Reading(ActivityState.Failed, 164, 42), false);
        tracker.Update(Reading(ActivityState.Waiting, 165, 42), false);
        Check(tracker.State == ActivityState.Waiting && !tracker.Update(Reading(ActivityState.Failed, 166, 42), false)
            && tracker.State == ActivityState.Failed, "Waiting takes priority without dropping the unread failure");
        tracker.Update(Reading(ActivityState.Working, 167, 42), false);
        Check(tracker.State == ActivityState.Working && tracker.WorkingSince == time.AddSeconds(167)
            && tracker.Update(Reading(ActivityState.Idle, 168, 42), false) && tracker.State == ActivityState.CompletedUnread,
            "A restarted task clears the failure and can complete normally");
        tracker.Update(Reading(ActivityState.Failed, 169, 42), false);
        tracker.Update(Reading(ActivityState.Offline, 170, 0), false);
        Check(tracker.State == ActivityState.Offline && tracker.Caption(time) == "", "Closing a failed window clears unread activity");

        ActivityState[] states = [ActivityState.CompletedUnread, ActivityState.Failed, ActivityState.Waiting, ActivityState.Waiting];
        Check(ActivityTracker.NextPending(states, -1) == 2 && ActivityTracker.NextPending(states, 2) == 3
            && ActivityTracker.NextPending(states[..2], 1) == 1 && ActivityTracker.NextPending(states[..1], -1) == 0
            && ActivityTracker.NextPending([ActivityState.Idle], 0) == -1,
            "The bell cycles waiting cards first, then failures, then unread completions");
        var pending = new PendingActivity(2, 1, 3);
        Check(pending.Count == 6 && pending.Summary == "待确认 2 / 失败 1 / 已完成 3"
            && pending.Highest == ActivityState.Waiting && (pending with { Waiting = 0 }).Highest == ActivityState.Failed
            && new PendingActivity(Completed: 3).Highest == ActivityState.CompletedUnread,
            "The bell counts all three states and uses the highest-priority badge");
    }

    private void CheckUiActivity()
    {
        UiActivity.Action Classify(string name = "", string id = "", string help = "", string status = "", string css = "") =>
            UiActivity.ClassifyControl(name, id, help, status, css);

        Check(new[] { "Stop", "Stop generating (Esc)", "Cancel generation", "Abort request", "Interrupt task", "Terminate current run",
            "停止", "取消生成", "中断回复", "终止当前任务" }.All(value => Classify(help: value) == UiActivity.Action.Stop)
            && Classify(name: new string('x', 121), status: "Stop responding") == UiActivity.Action.Stop,
            "UIA recognizes English and Chinese stop variants in HelpText and ItemStatus");
        Check(new[] { "Cancel", "Abort", "Terminate", "取消", "中断", "终止" }
                .All(value => Classify(value) == UiActivity.Action.ComposerStop)
            && Classify("Cancel upload") == UiActivity.Action.None && Classify("Stop recording") == UiActivity.Action.None
            && Classify("Cancel", id: "chat-cancel-button") == UiActivity.Action.Stop
            && Classify(css: "icon composer__stop-button square") == UiActivity.Action.Stop,
            "Short cancellation labels require composer context or an explicit chat action ID");
        Check(new[] { "Send", "Send a message", "Submit prompt (Enter)", "发送", "发送提示词", "提交请求" }
                .All(value => Classify(status: value) == UiActivity.Action.Send)
            && Classify(id: "composer-submit-button") == UiActivity.Action.Send
            && Classify(help: "停止", id: "composer-submit-button") == UiActivity.Action.Stop
            && Classify("Send feedback") == UiActivity.Action.None,
            "UIA recognizes send variants and a stop tooltip overrides a reused send ID");

        using var host = new HwndSource(new HwndSourceParameters("AI Switcher UIA fixture")
        {
            Width = 320, Height = 180, WindowStyle = unchecked((int)0x90000000), ExtendedWindowStyle = 0x08000080
        });
        var panel = new Wpf.StackPanel();
        var cancel = new Wpf.Button { Content = "取消" };
        var send = new ProbeButton(AutomationControlType.SplitButton) { Height = 28, IsEnabled = false };
        AutomationProperties.SetHelpText(send, "发送 (Enter)");
        var composer = new Wpf.GroupBox { Content = send };
        AutomationProperties.SetAutomationId(composer, "chat-composer");
        panel.Children.Add(cancel);
        panel.Children.Add(composer);
        host.RootVisual = panel;
        var window = new WindowInfo(host.Handle, (uint)Environment.ProcessId, "fixture", "", "", "", "");

        ActivityState Probe()
        {
            panel.UpdateLayout();
            var frame = new DispatcherFrame();
            var task = Task.Run(() => UiActivity.Probe(window)).WaitAsync(TimeSpan.FromSeconds(5));
            _ = task.ContinueWith(_ => { host.Dispatcher.InvokeAsync(() => frame.Continue = false); }, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            return task.GetAwaiter().GetResult().State;
        }

        Check(Probe() == ActivityState.Idle, "UIA sees a disabled split-button send tooltip and ignores a standalone cancel");
        panel.Children.Remove(cancel);
        composer.Content = cancel;
        Check(Probe() == ActivityState.Working, "UIA treats short cancel as Working inside the chat composer");
        cancel.IsEnabled = false;
        Check(Probe() == ActivityState.Unknown, "UIA ignores disabled stop controls");
        var stop = new ProbeButton(AutomationControlType.Custom) { Height = 28 };
        AutomationProperties.SetHelpText(stop, "Stop generating");
        composer.Content = stop;
        Check(Probe() == ActivityState.Working, "UIA reads an unnamed custom stop control through HelpText");
        var approval = new ProbeButton(AutomationControlType.Hyperlink) { Height = 28 };
        AutomationProperties.SetItemStatus(approval, "允许一次");
        panel.Children.Add(approval);
        Check(Probe() == ActivityState.Waiting, "An Invoke-enabled control with approval ItemStatus takes priority over Working");
        approval.Visibility = System.Windows.Visibility.Collapsed;
        composer.Content = send;
        Check(Probe() == ActivityState.Idle, "UIA returns to Idle after the stop is removed and approval is hidden");
    }

    private sealed class ProbeButton(AutomationControlType kind) : Wpf.Button
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new ProbePeer(this, kind);

        private sealed class ProbePeer(ProbeButton owner, AutomationControlType kind) : ButtonAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => kind;
        }
    }

    private void CheckAntigravityActivity(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "antigravity-fixture.db");
        Check(AntigravityActivity.ReadSummary(path) == ActivityState.Unknown && !File.Exists(path),
            "Antigravity fallback leaves a missing database untouched");
        if (sqlite3_open_v2(path, out var database, 6, IntPtr.Zero) != 0) throw new InvalidOperationException("Fixture database could not open.");
        try
        {
            void Sql(string sql)
            {
                if (sqlite3_exec(database, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                    throw new InvalidOperationException("Fixture SQL failed.");
            }
            Sql("""
                PRAGMA journal_mode=WAL;
                CREATE TABLE conversation_summaries (status TEXT, not_fully_idle NUMERIC, killed NUMERIC, last_modified_time DATETIME);
                INSERT INTO conversation_summaries VALUES
                    ('CASCADE_RUN_STATUS_RUNNING', 1, 0, datetime('now', '-4 minutes')),
                    ('CASCADE_RUN_STATUS_RUNNING', 1, 1, datetime('now')),
                    ('CASCADE_RUN_STATUS_RUNNING', 0, 0, datetime('now')),
                    ('CASCADE_RUN_STATUS_RUNNING', 1, 0, datetime('now', '+1 hour'));
                """);
            Check(AntigravityActivity.ReadSummary(path) == ActivityState.Unknown,
                "Antigravity ignores stale, killed, inconsistent and future runs");
            Sql("""
                INSERT INTO conversation_summaries VALUES
                    ('CASCADE_RUN_STATUS_RUNNING', 1, 0, strftime('%Y-%m-%d %H:%M:%f+00:00', 'now', '-10 seconds')),
                    ('CASCADE_RUN_STATUS_IDLE', 0, 0, datetime('now'));
                """);
            Check(AntigravityActivity.ReadSummary(path) == ActivityState.Working,
                "Antigravity reads a live WAL and prioritizes recent running conversations");
            Sql("UPDATE conversation_summaries SET status = 'CASCADE_RUN_STATUS_IDLE', not_fully_idle = 0 WHERE last_modified_time LIKE '%+00:00';");
            Check(AntigravityActivity.ReadSummary(path) == ActivityState.Idle, "Antigravity returns to Idle when the recent run ends");
        }
        finally { sqlite3_close(database); }
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out IntPtr database, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr context, IntPtr error);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr database);

    private void CheckFailureProbe()
    {
        var retry = new Rect(18, 55, 130, 28);
        var message = new Rect(18, 26, 235, 24);
        var elsewhere = new Rect(260, 135, 235, 24);
        Check(UiActivity.IsRetryButton("Try again") && UiActivity.IsRetryButton("Retry")
            && UiActivity.IsRetryButton("重试") && UiActivity.IsRetryButton("重新尝试")
            && !UiActivity.IsRetryButton("Regenerate") && !UiActivity.IsRetryButton("重新生成"),
            "Only dedicated retry buttons supply failure evidence");
        Check(UiActivity.IsFailureMessage("Something went wrong", "text", false, message, [retry])
            && UiActivity.IsFailureMessage("请求失败", "text", false, message, [retry])
            && UiActivity.IsFailureMessage("Failed", "text", false, message, [retry]),
            "A visible and explicit error message near a retry button marks a failure");
        Check(!UiActivity.IsFailureMessage("Something went wrong", "text", false, message, [])
            && !UiActivity.IsFailureMessage("Something went wrong", "text", false, elsewhere, [retry])
            && !UiActivity.IsFailureMessage("Something went wrong", "text", true, message, [retry])
            && !UiActivity.IsFailureMessage("Error handling examples", "text", false, message, [retry]),
            "Retry detection excludes hidden, unrelated and non-error text");
        Check(UiActivity.IsFailureMessage("网络错误，请重试", "alert", false, message, [])
            && !UiActivity.IsFailureMessage("网络错误，请重试", "alert", true, message, [])
            && !UiActivity.IsFailureMessage("Error handling examples", "alert", false, message, []),
            "Alert roles require visible text with explicit error wording");
    }

    private void CheckGeometry()
    {
        var work = new Rectangle(2560, -401, 1441, 2459);
        var (top, bottom) = WindowMover.Split(work, SplitMode.TopBottom);
        var (left, right) = WindowMover.Split(work, SplitMode.LeftRight);
        Check(top == new Rectangle(2560, -401, 1441, 1229) && top.Bottom == bottom.Top
            && bottom.Bottom == work.Bottom && Rectangle.Union(top, bottom) == work, "Vertical split covers odd-sized usable work area exactly");
        Check(left == new Rectangle(2560, -401, 720, 2459) && left.Right == right.Left
            && right.Right == work.Right && Rectangle.Union(left, right) == work, "Horizontal split covers work area without crossing the AppBar edge");
    }

    private void CheckSplitMonitors()
    {
        var landscape = new MonitorInfo(new IntPtr(1), "left", new(-2560, 0, 2560, 1440),
            new(-2560, 0, 2560, 1400), true, 96);
        var portrait = new MonitorInfo(new IntPtr(2), "right", new(0, -200, 1440, 2560),
            new(0, -200, 1440, 2520), false, 96);
        MonitorInfo[] monitors = [portrait, landscape];
        var bar = new Rectangle(portrait.WorkArea.Left, portrait.WorkArea.Bottom - 54, portrait.WorkArea.Width, 54);

        var leftRight = DockForm.SelectMonitor(monitors, "", SplitMode.LeftRight);
        Check(leftRight == landscape && DockForm.WorkArea(leftRight, bar) == landscape.WorkArea,
            "Left/right uses the left landscape monitor's work area");

        var topBottom = DockForm.SelectMonitor(monitors, "", SplitMode.TopBottom);
        var portraitWork = DockForm.WorkArea(topBottom, bar);
        Check(topBottom == portrait && portraitWork.Bottom == bar.Top
            && DockForm.WorkArea(portrait with { WorkArea = portraitWork }, bar) == portraitWork,
            "Top/bottom uses the right portrait monitor and avoids the AppBar exactly once");

        Check(DockForm.SelectMonitor(monitors, landscape.Device, SplitMode.TopBottom) == landscape
            && DockForm.SelectMonitor(monitors, landscape.Device, SplitMode.LeftRight) == landscape,
            "A configured toolbar monitor is used when there is no other landscape monitor");

        var square = new MonitorInfo(new IntPtr(3), "square", new(-3660, 0, 1100, 1100),
            new(-3660, 0, 1100, 1060), false, 96);
        Check(DockForm.SelectMonitor([.. monitors, square], "", SplitMode.LeftRight) == square,
            "Left/right picks the leftmost landscape candidate and includes square displays");

        var sameLeft = square with { Bounds = new(landscape.Bounds.Left, -1100, 1100, 1100) };
        Check(DockForm.SelectMonitor([sameLeft, .. monitors], "", SplitMode.LeftRight) == landscape,
            "Left/right prefers the primary landscape display when left edges tie");

        var singleBar = new Rectangle(landscape.WorkArea.Left, landscape.WorkArea.Bottom - 54, landscape.WorkArea.Width, 54);
        var singleLeftRight = DockForm.SelectMonitor([landscape], "", SplitMode.LeftRight);
        Check(singleLeftRight == landscape
            && DockForm.SelectMonitor([landscape], "", SplitMode.TopBottom) == landscape
            && DockForm.WorkArea(singleLeftRight, singleBar).Bottom == singleBar.Top,
            "Both split modes fall back to the only display and respect its AppBar");
    }

    private void CheckDelivery()
    {
        var text = new DataObject(DataFormats.UnicodeText, "这是测试");
        string[] files = [@"D:\样例\图像.png", @"D:\样例\笔记.txt"];
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, false, files);
        data.SetData(DataFormats.UnicodeText, false, "ignored when files are present");
        Check(ContextPayload.Accepts(text) && ContextPayload.FromDrop(text)?.Text == "这是测试"
            && ContextPayload.FromDrop(text)?.Files.Length == 0, "Drag captures Unicode text as a paste-only payload");
        Check(ContextPayload.Accepts(data) && ContextPayload.FromDrop(data)?.Files.SequenceEqual(files) == true
            && ContextPayload.FromDrop(data)?.Text == null, "File drag keeps all filenames and takes precedence over text");
        Check(!ContextPayload.Accepts(new DataObject(DataFormats.Html, "<p>x</p>")) && ContextPayload.FromDrop(null) == null,
            "Unsupported drag formats do not produce payloads");
        (string Id, bool Open)[] slots = [("a", true), ("b", false), ("c", true)];
        Check(ContextDelivery.SelectedSlots(null, slots).SequenceEqual(["a", "c"])
            && ContextDelivery.SelectedSlots(["b", "old", "a"], slots).SequenceEqual(["a", "b"])
            && ContextDelivery.SelectedSlots([], slots).Count == 0, "Broadcast defaults to open slots and remembers explicit choices in slot order");
        var missing = new WindowInfo(IntPtr.Zero, 0, "", "", "", "", "");
        using var cancellation = new CancellationTokenSource();
        Check(!ContextDelivery.Paste(missing, new ContextPayload("Never pasted", []), true, cancellation.Token).GetAwaiter().GetResult(),
            "Delivery refuses to paste or send when the target cannot own foreground focus");
    }

    private void CheckPlacement()
    {
        var monitor = Native.Monitors().First();
        using var window = new Form { Text = "AI Switcher placement fixture", ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(monitor.WorkArea.X + 80,
                monitor.WorkArea.Y + 100, 490, 345) };
        window.Show();
        var info = new WindowInfo(window.Handle, (uint)Environment.ProcessId, "fixture", "", "", window.Text, "");
        var original = Native.Frame(window.Handle);
        var work = new Rectangle(monitor.WorkArea.X + 130, monitor.WorkArea.Y + 140, 600, 410);
        var (top, bottom) = WindowMover.Split(work, SplitMode.TopBottom);
        var mover = new WindowMover();
        Check(AwaitUi(mover.Place(info, top, false, work)) && FrameNear(Native.Frame(window.Handle), top),
            "Native placement fits a real WinForms window inside the upper pane");
        window.MinimumSize = new Size(300, 300);
        bool fits = AwaitUi(mover.Place(info, bottom, false, work));
        Check(!fits && Native.Frame(window.Handle).Bottom <= work.Bottom + 2,
            "A real minimum-size window is kept above the AppBar boundary");
        window.MinimumSize = Size.Empty;
        Check(mover.RestoreOriginals() == 1 && FrameNear(Native.Frame(window.Handle), original),
            "Native placement snapshot restores an actual window");
    }

    private static bool FrameNear(Rectangle actual, Rectangle expected) => Math.Abs(actual.Left - expected.Left) < 12
        && Math.Abs(actual.Top - expected.Top) < 12 && Math.Abs(actual.Width - expected.Width) < 12
        && Math.Abs(actual.Height - expected.Height) < 12;

    private static T AwaitUi<T>(Task<T> task)
    {
        while (!task.IsCompleted)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        return task.GetAwaiter().GetResult();
    }

    private void CheckHoverTip()
    {
        var work = Screen.PrimaryScreen!.WorkingArea;
        using var owner = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(work.Left, work.Top + work.Height / 2, 360, 120)
        };
        var anchor = new Button { Bounds = new Rectangle(150, 65, 36, 28) };
        owner.Controls.Add(anchor);
        owner.Show();

        using var tip = new HoverTipPopup();
        tip.ShowFor(anchor, "ChatGPT · Ctrl+Alt+2\n待确认：需要授权");
        Native.GetWindowRect(tip.Handle, out var frame);
        var style = Native.GetWindowLongPtr(tip.Handle, Native.GWL_EXSTYLE).ToInt64();
        const int tipStyle = Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW
            | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
        Check(tip.Visible && tip.Region == null && (style & tipStyle) == tipStyle && Native.GetForegroundWindow() != tip.Handle,
            "Hover tip uses a visible click-through layered window without taking focus");
        int Px(int value) => (int)Math.Round(value * anchor.DeviceDpi / 96f);
        int center = anchor.PointToScreen(new Point(anchor.Width / 2, 0)).X;
        Check(frame.Bottom - Px(12) == owner.Top - Px(5) && frame.Left + (frame.Right - frame.Left) / 2 == center,
            "Hover tip centers above the toolbar even when the anchor is on its second row");

        anchor.Left = 8;
        tip.ShowFor(anchor, new string('宽', work.Width));
        Native.GetWindowRect(tip.Handle, out frame);
        Check(tip.Visible && frame.Left == work.Left && frame.Right <= work.Right
            && frame.Bottom - Px(12) == owner.Top - Px(5),
            "A visible hover tip stays inside the horizontal work area after an oversized update");
    }

    private void CheckDialogs()
    {
        var apps = Settings.Defaults();
        using var manager = new SlotManagerForm(apps, Native.Monitors().First());
        manager.Show();
        var controls = Children(manager).ToArray();
        Button Button(string text) => controls.OfType<Button>().Single(button => button.Text == text);
        Button("新增空白槽位").PerformClick();
        var editor = controls.OfType<TextBox>().ToDictionary(field => field.AccessibleName!);
        editor["显示名称"].Text = "测试 AI";
        editor["进程名"].Text = "Fixture";
        editor["主题色"].Text = "#4268B8";
        Button("上移").PerformClick();
        Check(manager.Slots[4].Name == "测试 AI" && manager.Slots[4].ProcessName == "Fixture"
            && manager.Slots[4].ThemeColor == "#4268B8", "Slot manager adds, edits and reorders through its controls");
        Button("下移").PerformClick();
        Button("删除").PerformClick();
        Check(manager.Slots.Select(app => app.Id).SequenceEqual(apps.Select(app => app.Id))
            && apps.Count == 5, "Slot manager deletes the chosen slot and preserves the input settings until saved");
        Button("删除").PerformClick();
        Button("重置为默认 5 个").PerformClick();
        Check(manager.Slots.Select(app => app.Id).SequenceEqual(apps.Select(app => app.Id)), "Slot manager resets the original five slots");
        manager.Close();

        using var broadcast = new BroadcastForm(apps.Select((app, index) => (app, index < 2)).ToArray(),
            null, true, new Point(934, 800), new Rectangle(0, 0, 1000, 810));
        broadcast.Show();
        int gap = (int)Math.Round(8 * broadcast.DeviceDpi / 96f);
        Check(broadcast.Bottom == 800 - gap && broadcast.Right == 934 && broadcast.Region == null,
            "Broadcast keeps a DPI-scaled gap above the toolbar without clipping the window");
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            Check(Native.DwmGetWindowAttributeInt(broadcast.Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE,
                    out int corner, sizeof(int)) == 0 && corner == Native.DWMWCP_ROUND
                && Native.DwmGetWindowAttributeInt(broadcast.Handle, Native.DWMWA_NCRENDERING_ENABLED,
                    out int rendering, sizeof(int)) == 0 && rendering != 0,
                "Broadcast enables native Windows 11 frame rendering and round corners");

        var dialogControls = Children(broadcast).ToArray();
        var send = dialogControls.OfType<Button>().Single(button => button.Text.StartsWith("执行"));
        var prompt = dialogControls.OfType<TextBox>().Single();
        bool emptyDisabled = !send.Enabled;
        prompt.Text = "群问测试";
        Check(emptyDisabled && send.Enabled && broadcast.AutoSend && broadcast.SelectedSlots.SequenceEqual(["antigravity", "codex"]),
            "Broadcast controls validate the prompt and show selected open AI with auto-send enabled");
    }

    private static IEnumerable<Control> Children(Control control) =>
        control.Controls.Cast<Control>().SelectMany(child => Children(child).Prepend(child));

    private void CheckRendering(string directory, string? preview)
    {
        var defaults = Settings.Defaults();
        using var surface = new DockSurface();
        surface.SetSlots(defaults, directory);
        surface.Size = new Size(1000, DockSurface.LogicalHeight(1000, defaults.Count));
        surface.PerformLayout();
        Check(surface.Height == 54 && surface.Cards.Last().Right < surface.ToolButtons[DockAction.Pending].Left
            && surface.ToolButtons.Count == 9 && surface.ToolButtons.Values.All(button => surface.ClientRectangle.Contains(button.Bounds)),
            "Five cards and nine vector tools fit one 54 px row at 1000 px");
        var first = surface.Cards[0];
        first.Activity = ActivityState.Idle;
        using var idle = Render(first);
        first.Activity = ActivityState.Unknown;
        using var unknown = Render(first);
        first.Activity = ActivityState.Offline;
        using var offline = Render(first);
        Check(Same(idle, unknown) && !Same(idle, offline), "Idle and Unknown omit status marks, while Offline dims its card");
        int Px(float value) => (int)Math.Round(value * first.DeviceDpi / 96f);
        foreach (var plain in new[] { idle, unknown, offline })
            Check(plain.GetPixel(plain.Width / 2, Px(2)).ToArgb() == DockTheme.Fog.ToArgb(),
                "An inactive card leaves room around its frame with no colored halo");

        foreach (var (state, caption) in new[]
        {
            (ActivityState.Working, "工作中 0:42"), (ActivityState.Waiting, "待确认"),
            (ActivityState.Failed, "失败"), (ActivityState.CompletedUnread, "已完成")
        })
        {
            first.Activity = state;
            first.Caption = caption;
            first.Pulse = 0;
            using var quiet = Render(first);
            first.Pulse = 1;
            using var bright = Render(first);
            var (glow, _, tint) = DockTheme.ActivityColors(state);
            float far = HaloStrength(bright.GetPixel(bright.Width / 2, Px(1)), glow);
            float near = HaloStrength(bright.GetPixel(bright.Width / 2, Px(3)), glow);
            float side = HaloStrength(bright.GetPixel(Px(2), bright.Height / 2), glow);
            float bottom = HaloStrength(bright.GetPixel(bright.Width / 2, bright.Height - Px(2)), glow);
            bool fading = far > 0.015f && near > far && side > 0.1f && bottom > 0.1f
                && bright.GetPixel(bright.Width / 2, 0).ToArgb() == DockTheme.Fog.ToArgb()
                && bright.GetPixel(0, 0).ToArgb() == DockTheme.Fog.ToArgb()
                && bright.GetPixel(Px(7), bright.Height / 2).ToArgb() == tint.ToArgb();
            Check(fading, $"{state} renders a fading halo on every edge, rounded corners and a tinted card"
                + (fading ? "" : $" (outer {far:F3}, inner {near:F3}, side {side:F3}, bottom {bottom:F3})"));
            Check(state is ActivityState.Working or ActivityState.Waiting
                ? near > HaloStrength(quiet.GetPixel(quiet.Width / 2, Px(3)), glow)
                : Same(quiet, bright), $"{state} uses the expected animated or steady halo");
            first.IsCurrent = true;
            using var current = Render(first);
            Check(current.GetPixel(Px(7), current.Height / 2).ToArgb() == Color.White.ToArgb()
                && current.GetPixel(current.Width / 2, current.Height - Px(7)).ToArgb() == first.Accent.ToArgb()
                && HaloStrength(current.GetPixel(Px(2), current.Height / 2), glow) > 0.05f,
                $"Current {state} keeps a white card, brand bar and state halo");
            first.IsCurrent = false;
        }

        var bell = surface.ToolButtons[DockAction.Pending];
        foreach (var pending in new[] { new PendingActivity(1, 1, 1), new PendingActivity(0, 1, 1), new PendingActivity(0, 0, 1) })
        {
            bell.Pending = pending;
            using var rendered = Render(bell);
            var (_, badge, _) = DockTheme.ActivityColors(pending.Highest);
            int diameter = (int)Math.Round(13 * bell.DeviceDpi / 96f);
            int badgePixels = 0;
            for (int y = 0; y < diameter; y++)
                for (int x = rendered.Width - diameter; x < rendered.Width; x++)
                    if (rendered.GetPixel(x, y).ToArgb() == badge.ToArgb()) badgePixels++;
            Check(badgePixels > 10, $"The bell paints its badge in the {pending.Highest} color");
        }

        var custom = new AppProfile { Id = "custom", Name = "星辰" };
        using var fallback = ProductIcons.Load(custom, directory);
        using var overrideImage = new Bitmap(13, 11);
        overrideImage.SetPixel(1, 1, Color.Red);
        ProductIcons.Save(directory, custom.Id, overrideImage);
        using var loaded = ProductIcons.Load(custom, directory);
        File.WriteAllText(Path.Combine(directory, "icons", custom.Id + ".png"), "invalid icon");
        using var corruptFallback = ProductIcons.Load(custom, directory);
        Check(fallback.Width == 96 && loaded.Size == overrideImage.Size && loaded.GetPixel(1, 1).R == 255
            && corruptFallback.Width == fallback.Width, "A custom PNG overrides generated icons and an invalid PNG falls back to a monogram");
        var chatGpt = defaults.Single(app => app.Id == "codex");
        using var chatGptIcon = ProductIcons.Load(chatGpt, directory);
        Check(chatGptIcon.Size == new Size(96, 96)
            && DockTheme.Accent(chatGpt).ToArgb() == Color.FromArgb(49, 64, 89).ToArgb(),
            "ChatGPT uses a generated monogram with the dark blue-gray accent");

        var nine = defaults.Concat(Enumerable.Range(1, 4).Select(index => new AppProfile { Id = "extra-" + index, Name = "自定义 " + index })).ToArray();
        surface.SetSlots(nine, directory);
        surface.Size = new Size(1000, DockSurface.LogicalHeight(1000, nine.Length));
        surface.PerformLayout();
        Check(surface.Height == 89 && surface.Cards.Length == 9 && surface.Cards.All(button => surface.ClientRectangle.Contains(button.Bounds))
            && surface.ToolButtons.Values.All(button => button.Top >= surface.Cards[0].Bottom - 1 && surface.ClientRectangle.Contains(button.Bounds)),
            "Nine slots at 1000 px move the tools to a complete second row");

        if (preview != null)
        {
            // Use a generated monogram, even if this machine has a local Muse icon.
            using var previewMuse = ProductIcons.Load(new AppProfile { Id = "preview-muse", Name = "Muse" }, directory);
            ProductIcons.Save(directory, "muse", previewMuse);
        }
        surface.SetSlots(defaults, directory);
        surface.Size = new Size(1440, 54);
        surface.PerformLayout();
        var cards = surface.Cards;
        cards[0].Activity = ActivityState.Working; cards[0].Caption = "工作中 0:42"; cards[0].Pulse = 0.86f;
        cards[1].Activity = ActivityState.Failed; cards[1].Caption = "失败";
        cards[1].IsCurrent = true;
        cards[2].Activity = ActivityState.Waiting; cards[2].Caption = "待确认"; cards[2].Pulse = 0.75f;
        cards[3].Activity = ActivityState.CompletedUnread; cards[3].Caption = "已完成"; cards[3].Pulse = 0;
        cards[4].Activity = ActivityState.Idle;
        bell.Pending = new PendingActivity(1, 1, 1);
        using var image = Render(surface);
        Check(cards[0].Left < 16 && surface.ToolButtons[DockAction.Settings].Right >= 1420
            && surface.Controls.Count == 14 && image.GetPixel(0, 10).ToArgb() == DockTheme.Fog.ToArgb(),
            "1440 px preview uses the actual light dock controls without a brand column");
        if (preview != null) image.Save(preview, ImageFormat.Png);
    }

    private static Bitmap Render(Control control)
    {
        var image = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(image, control.ClientRectangle);
        return image;
    }

    private static float HaloStrength(Color pixel, Color glow)
    {
        var fog = DockTheme.Fog;
        int r = glow.R - fog.R, g = glow.G - fog.G, b = glow.B - fog.B;
        return ((pixel.R - fog.R) * r + (pixel.G - fog.G) * g + (pixel.B - fog.B) * b)
            / (float)(r * r + g * g + b * b);
    }

    private static bool Same(Bitmap first, Bitmap second)
    {
        for (int y = 0; y < first.Height; y++)
            for (int x = 0; x < first.Width; x++)
                if (first.GetPixel(x, y) != second.GetPixel(x, y)) return false;
        return true;
    }
}
