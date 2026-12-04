using System.Collections.Specialized;
using System.Runtime.InteropServices;

namespace AISwitcher;

internal sealed record ContextPayload(string? Text, string[] Files)
{
    public static ContextPayload? FromDrop(IDataObject? data)
    {
        if (data?.GetData(DataFormats.FileDrop, false) is string[] { Length: > 0 } files) return new(null, files);
        return data?.GetData(DataFormats.UnicodeText, false) is string { Length: > 0 } text ? new(text, []) : null;
    }

    public static bool Accepts(IDataObject? data) => data != null
        && (data.GetDataPresent(DataFormats.FileDrop, false) || data.GetDataPresent(DataFormats.UnicodeText, false));

    public void PutOnClipboard()
    {
        if (Files.Length == 0) Clipboard.SetText(Text!, TextDataFormat.UnicodeText);
        else
        {
            var list = new StringCollection();
            list.AddRange(Files);
            Clipboard.SetFileDropList(list);
        }
    }
}

internal static class ContextDelivery
{
    public static List<string> SelectedSlots(IReadOnlyList<string>? saved, IEnumerable<(string Id, bool Open)> slots) =>
        slots.Where(slot => saved?.Contains(slot.Id) ?? slot.Open).Select(slot => slot.Id).ToList();

    public static async Task<bool> Paste(WindowInfo window, ContextPayload payload, bool send, CancellationToken cancellation)
    {
        // The destination app owns focus. Check again after each delay and immediately before injecting input.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(attempt == 0 ? 230 : 80, cancellation);
            if (!Ready(window)) return false;
            if (!ModifiersReleased()) continue;
            try { payload.PutOnClipboard(); }
            catch (ExternalException) when (attempt < 4) { continue; }
            if (!Ready(window) || !ModifiersReleased() || !Press(0x11, 0x56)) return false;
            await Task.Delay(send ? 330 : 200, cancellation);
            return !send || (Ready(window) && ModifiersReleased() && Press(0x0D));
        }
        return false;
    }

    private static bool Ready(WindowInfo window) => window.StillExists && Native.GetForegroundWindow() == window.Handle;
    private static bool ModifiersReleased() => (Native.GetAsyncKeyState((int)Keys.ControlKey) & 0x8000) == 0
        && (Native.GetAsyncKeyState((int)Keys.ShiftKey) & 0x8000) == 0
        && (Native.GetAsyncKeyState((int)Keys.Menu) & 0x8000) == 0
        && (Native.GetAsyncKeyState((int)Keys.LWin) & 0x8000) == 0
        && (Native.GetAsyncKeyState((int)Keys.RWin) & 0x8000) == 0;

    private static bool Press(params ushort[] keys)
    {
        var inputs = keys.Select(key => Key(key, 0)).Concat(keys.Reverse().Select(key => Key(key, 2))).ToArray();
        return Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.Input>()) == inputs.Length;
    }

    private static Native.Input Key(ushort key, uint flags) => new()
        { Type = 1, Keyboard = new Native.KeyboardInput { Key = key, Flags = flags } };
}
