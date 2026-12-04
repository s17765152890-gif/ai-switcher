using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Rect = System.Windows.Rect;

namespace AISwitcher;

internal enum ActivityState { Offline, Unknown, Idle, Working, Waiting, CompletedUnread, Failed }

internal static class ActivityLabels
{
    public static string Label(ActivityState state) => state switch
    {
        ActivityState.Working => "工作中",
        ActivityState.Idle => "就绪",
        ActivityState.Waiting => "待确认",
        ActivityState.Failed => "失败",
        ActivityState.CompletedUnread => "已完成",
        ActivityState.Offline => "未打开",
        _ => "待检测"
    };
}

internal sealed record ActivityTarget(string Id, WindowInfo? Window);
internal sealed record ActivityReading(ActivityState State, string Source, string Detail, DateTime ObservedAtUtc, long WindowHandle, uint ProcessId);

// Each provider has its own background MTA thread. A slow/unresponsive application's
// accessibility provider cannot block the dock or other indicators.
internal sealed class ActivityMonitor : IDisposable
{
    private readonly ConcurrentDictionary<string, ActivityReading> _readings = new();
    private ActivityTarget[] _targets = [];
    private volatile bool _disposed;

    public ActivityMonitor(IEnumerable<string> ids)
    {
        foreach (string id in ids)
        {
            var thread = new Thread(() => Run(id)) { IsBackground = true, Name = "AI activity · " + id };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
    }

    public void UpdateTargets(ActivityTarget[] targets) => Volatile.Write(ref _targets, targets);

    public ActivityReading Read(string id, WindowInfo? window)
    {
        if (window == null || !window.StillExists)
            return new(ActivityState.Offline, "window", "软件窗口未打开", DateTime.UtcNow, 0, 0);
        if (_readings.TryGetValue(id, out var reading) && reading.WindowHandle == window.Handle.ToInt64()
            && reading.ProcessId == window.ProcessId && DateTime.UtcNow - reading.ObservedAtUtc < TimeSpan.FromSeconds(7)) return reading;
        return new(ActivityState.Unknown, "pending", "正在检测任务状态", DateTime.UtcNow, window.Handle.ToInt64(), window.ProcessId);
    }

    private void Run(string id)
    {
        while (!_disposed)
        {
            Thread.Sleep(1100);
            if (_disposed) return;
            var target = Volatile.Read(ref _targets).FirstOrDefault(t => t.Id == id);
            if (target?.Window is not { StillExists: true } window) continue;
            ActivityReading reading;
            try
            {
                reading = UiActivity.Probe(window);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
            {
                reading = new(ActivityState.Unknown, "unavailable", "暂时无法读取任务状态，正在重试", DateTime.UtcNow, window.Handle.ToInt64(), window.ProcessId);
            }
            if (reading.State == ActivityState.Unknown && id == "antigravity"
                && window.ProcessName.Equals("Antigravity", StringComparison.OrdinalIgnoreCase))
                reading = AntigravityActivity.Probe(window) ?? reading;
            if (!_disposed) _readings[id] = reading;
        }
    }

    public void Dispose() => _disposed = true;
}

internal static class UiActivity
{
    internal enum Action { None, Stop, ComposerStop, Send, Waiting, Retry }

    private static readonly Regex StopName = new(
        @"^(?:stop|interrupt|(?:stop|interrupt|cancel|abort|terminate) (?:the )?(?:current )?(?:generating|generation|response|responding|streaming|request|run|running|execution|task|turn|agent)|停止|(?:停止|取消|中断|终止)(?:当前)?(?:生成(?:回复)?|响应|回答|回复|请求|运行|执行|任务|工作))(?:\s*[（(][^）)]{0,40}[）)])?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(50));
    private static readonly Regex StopId = new(
        @"(?:^|\s)(?:(?:composer|prompt|chat|message)[-_]+(?:stop|cancel|interrupt|abort|terminate)(?:[-_]?button)?|stop(?:[-_]?(?:button|generating|generation))?)(?=\s|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(50));
    private static readonly Regex ComposerStopName = new(@"^(?:cancel|abort|terminate|取消|中断|终止)(?:\s*[（(][^）)]{0,40}[）)])?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(50));
    private static readonly Regex ComposerRegion = new(
        @"(?:^|[^\p{L}\p{N}])(?:composer|(?:chat|prompt|message|conversation)[-_ ]?(?:input|editor|composer|box)|输入(?:框|区|消息)|消息输入)(?=$|[^\p{L}\p{N}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(50));
    private static readonly Regex SendName = new(@"^(?:(?:send|submit)(?: (?:a )?(?:message|prompt|request))?|发送(?:消息|信息|提问|提示词|请求)?|提交(?:消息|提问|提示词|请求)?)(?:\s*[（(][^）)]{0,40}[）)])?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(50));
    private static readonly Regex SendId = new(@"(?:^|\s)(?:(?:composer|prompt|chat|message)[-_]+(?:send|submit)(?:[-_]?button)?|send[-_]?button)(?=\s|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(50));
    private static readonly HashSet<string> WaitingNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Allow once", "Approve", "Approve once", "Allow this time", "Allow for this session",
        "Approve command", "Run command", "Confirm execution",
        "允许一次", "允许本次", "始终允许", "批准本次", "批准", "确认执行", "运行此命令", "继续执行"
    };

    private static readonly HashSet<string> RetryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Try again", "Retry", "重试", "重新尝试"
    };
    private static readonly Regex ErrorMessage = new(
        @"^(?:(?:something went wrong|an error occurred|there was an error|network error|request failed|generation failed|failed to (?:generate|load|send|connect|complete|fetch))\b|(?:error|failed)[:：]|出错了?|失败[:：]|发生(?:了)?错误|网络错误|请求失败|无法生成|生成失败)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(50));
    private static readonly string[] AlertRoles = ["alert", "alert dialog", "error", "warning", "notification", "警报", "错误", "警告", "通知"];
    private static readonly Condition AlertCondition = new OrCondition(AlertRoles.Select(role =>
        (Condition)new PropertyCondition(AutomationElement.LocalizedControlTypeProperty, role, PropertyConditionFlags.IgnoreCase)).ToArray());
    private static readonly Condition ErrorTextCondition = new OrCondition(AlertCondition,
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
    private static readonly Condition ActionCondition = new OrCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.SplitButton),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group),
        new PropertyCondition(AutomationElement.IsInvokePatternAvailableProperty, true));

    internal static bool IsRetryButton(string name) => RetryNames.Contains(name);

    internal static Action ClassifyControl(string name, string automationId, string helpText, string itemStatus, string className)
    {
        name = name.Trim();
        helpText = helpText.Trim();
        itemStatus = itemStatus.Trim();
        bool Matches(Regex pattern) => (name.Length <= 120 && pattern.IsMatch(name))
            || (helpText.Length <= 120 && pattern.IsMatch(helpText)) || (itemStatus.Length <= 120 && pattern.IsMatch(itemStatus));
        bool HasId(Regex pattern) => (automationId.Length <= 160 && pattern.IsMatch(automationId))
            || (className.Length <= 240 && pattern.IsMatch(className));

        if (Matches(StopName) || HasId(StopId)) return Action.Stop;
        if (Matches(ComposerStopName)) return Action.ComposerStop;
        if (WaitingNames.Contains(name) || WaitingNames.Contains(helpText) || WaitingNames.Contains(itemStatus)) return Action.Waiting;
        if (IsRetryButton(name) || IsRetryButton(helpText) || IsRetryButton(itemStatus)) return Action.Retry;
        if (Matches(SendName) || HasId(SendId)) return Action.Send;
        return Action.None;
    }

    internal static bool IsComposer(string value) => value.Length <= 240 && ComposerRegion.IsMatch(value);

    internal static bool IsFailureMessage(string name, string role, bool offscreen, Rect bounds, IReadOnlyList<Rect> retries)
    {
        string text = name.Trim();
        if (offscreen || text.Length > 240) return false;
        bool error = ErrorMessage.IsMatch(text);
        if (error && AlertRoles.Contains(role, StringComparer.OrdinalIgnoreCase)) return true;
        return (error || text.TrimEnd('.', '!', '。', '！').ToUpperInvariant() is "ERROR" or "FAILED" or "失败")
            && retries.Any(retry => NearRetry(retry, bounds));
    }

    public static ActivityReading Probe(WindowInfo window)
    {
        var root = AutomationElement.FromHandle(window.Handle);
        if (root == null) return Reading(window, ActivityState.Unknown, "窗口尚未提供任务状态");
        bool minimized = Native.IsIconic(window.Handle);
        var reading = ProbeTree(window, root, minimized);
        if (reading.State != ActivityState.Unknown || !Native.ClassName(window.Handle).StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal))
            return reading;

        // A Chromium renderer can expose its document through a separate child HWND.
        var renderers = new List<IntPtr>();
        Native.EnumChildWindows(window.Handle, (handle, _) =>
        {
            if ((minimized || Native.IsWindowVisible(handle)) && Native.ClassName(handle) == "Chrome_RenderWidgetHostHWND")
                renderers.Add(handle);
            return true;
        }, IntPtr.Zero);
        foreach (var handle in renderers)
        {
            var renderer = AutomationElement.FromHandle(handle);
            if (renderer == null) continue;
            var result = ProbeTree(window, renderer, minimized);
            if (result.State is ActivityState.Working or ActivityState.Waiting or ActivityState.Failed) return result;
            if (result.State == ActivityState.Idle) reading = result;
        }
        return reading;
    }

    private static ActivityReading ProbeTree(WindowInfo window, AutomationElement root, bool minimized)
    {
        var cache = new CacheRequest { TreeScope = TreeScope.Element, TreeFilter = Automation.RawViewCondition };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.HelpTextProperty);
        cache.Add(AutomationElement.ItemStatusProperty);
        cache.Add(AutomationElement.ClassNameProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.IsEnabledProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.LocalizedControlTypeProperty);
        bool stop = false, send = false;
        var retries = new List<Rect>();
        using (cache.Activate())
        {
            var controls = root.FindAll(TreeScope.Descendants, ActionCondition);
            foreach (AutomationElement control in controls)
            {
                var info = control.Cached;
                if (info.IsOffscreen && !minimized) continue;
                var action = ClassifyControl(info.Name, info.AutomationId, info.HelpText, info.ItemStatus, info.ClassName);
                if (action == Action.Send) send = true;
                if (!info.IsEnabled) continue;
                if (action == Action.Waiting) return Reading(window, ActivityState.Waiting, "软件正在等待确认或授权");
                if (action == Action.Stop || (action == Action.ComposerStop && !stop && InComposer(control, cache))) stop = true;
                if (action == Action.Retry && !info.IsOffscreen && !info.BoundingRectangle.IsEmpty)
                    retries.Add(info.BoundingRectangle);
            }
            if (stop) return Reading(window, ActivityState.Working, "检测到当前任务的停止控件");

            var messages = root.FindAll(TreeScope.Descendants, retries.Count == 0 ? AlertCondition : ErrorTextCondition);
            foreach (AutomationElement message in messages)
            {
                var info = message.Cached;
                if (IsFailureMessage(info.Name, info.LocalizedControlType, info.IsOffscreen, info.BoundingRectangle, retries))
                    return Reading(window, ActivityState.Failed, info.Name.Trim());
            }
        }
        if (send) return Reading(window, ActivityState.Idle, "检测到会话的发送控件");
        return Reading(window, ActivityState.Unknown, "暂未检测到任务控件，可激活窗口后重试");
    }

    private static bool InComposer(AutomationElement control, CacheRequest cache)
    {
        for (int depth = 0; control != null && depth < 8; depth++)
        {
            var info = control.Cached;
            if (info.ControlType == ControlType.Document || info.ControlType == ControlType.Window
                || info.LocalizedControlType.Contains("dialog", StringComparison.OrdinalIgnoreCase)
                || info.LocalizedControlType.Contains("对话框", StringComparison.Ordinal)) break;
            if (IsComposer(info.AutomationId) || IsComposer(info.ClassName) || IsComposer(info.Name)) return true;
            control = TreeWalker.RawViewWalker.GetParent(control, cache);
        }
        return false;
    }

    private static bool NearRetry(Rect retry, Rect message)
    {
        // Keep a retry control and its message in the same visible part of the conversation.
        double margin = Math.Max(72, retry.Height * 3);
        retry.Inflate(margin, margin);
        return retry.IntersectsWith(message);
    }

    private static ActivityReading Reading(WindowInfo window, ActivityState state, string detail)
        => new(state, "accessibility", detail, DateTime.UtcNow, window.Handle.ToInt64(), window.ProcessId);
}
