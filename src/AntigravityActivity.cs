using System.Runtime.InteropServices;

namespace AISwitcher;

internal static class AntigravityActivity
{
    private const int OpenReadOnly = 1;
    private static readonly string Database = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".gemini", "antigravity", "conversation_summaries.db");

    // A run left in the database after a crash must expire. Newer idle rows can
    // belong to another conversation, so recent running rows take precedence.
    private const string Query = """
        SELECT MAX(CASE
            WHEN status = 'CASCADE_RUN_STATUS_RUNNING' AND not_fully_idle = 1 THEN 2
            WHEN status = 'CASCADE_RUN_STATUS_IDLE' AND not_fully_idle = 0 THEN 1
        END)
        FROM conversation_summaries
        WHERE last_modified_time >= datetime('now', '-3 minutes')
          AND last_modified_time < datetime('now', '+6 seconds')
          AND killed = 0;
        """;

    public static ActivityReading? Probe(WindowInfo window)
    {
        var state = ReadSummary(Database);
        if (state == ActivityState.Unknown) return null;
        return new(state, "antigravity-local", state == ActivityState.Working ? "Antigravity 本地会话正在运行" : "Antigravity 本地会话已就绪",
            DateTime.UtcNow, window.Handle.ToInt64(), window.ProcessId);
    }

    internal static ActivityState ReadSummary(string path)
    {
        var state = ActivityState.Unknown;
        int result = sqlite3_open_v2(path, out var database, OpenReadOnly, IntPtr.Zero);
        try
        {
            if (result != 0) return state;
            result = sqlite3_exec(database, Query, (_, _, values, _) =>
            {
                state = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(values)) switch
                {
                    "2" => ActivityState.Working,
                    "1" => ActivityState.Idle,
                    _ => ActivityState.Unknown
                };
                return 0;
            }, IntPtr.Zero, IntPtr.Zero);
            return result == 0 ? state : ActivityState.Unknown;
        }
        finally { sqlite3_close(database); }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RowCallback(IntPtr context, int count, IntPtr values, IntPtr names);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out IntPtr database, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, RowCallback callback, IntPtr context, IntPtr error);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr database);
}
