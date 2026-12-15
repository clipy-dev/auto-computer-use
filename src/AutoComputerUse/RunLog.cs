using System.Text;
using System.Text.Json;

namespace AutoComputerUse;

/// <summary>
/// Local timing log, one JSON object per tool call (no telemetry, nothing leaves the machine).
/// %LOCALAPPDATA%\auto-computer-use\runs\yyyyMMdd-HHmmss.jsonl
/// Typed text is never written, only its length.
/// </summary>
public static class RunLog
{
    static StreamWriter? _w;
    public static string? Path_;
    public static bool Enabled = true;

    public static void Open(string? dir)
    {
        if (!Enabled) return;
        try
        {
            dir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "auto-computer-use", "runs");
            Directory.CreateDirectory(dir);
            Path_ = Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".jsonl");
            _w = new StreamWriter(new FileStream(Path_, FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false))
            { AutoFlush = true };
        }
        catch (Exception e) { Log.Error("run log disabled: " + e.Message); _w = null; }
    }

    public static void Write(string tool, string mode, bool ok, double totalMs, double gateMs, string? summary, string? error)
    {
        if (_w is null) return;
        try
        {
            using var ms = new MemoryStream();
            using (var j = new Utf8JsonWriter(ms))
            {
                j.WriteStartObject();
                j.WriteString("ts", DateTimeOffset.Now.ToString("O"));
                j.WriteString("tool", tool);
                j.WriteString("mode", mode);
                j.WriteBoolean("ok", ok);
                j.WriteNumber("total_ms", Math.Round(totalMs, 1));
                j.WriteNumber("gate_ms", Math.Round(gateMs, 1));
                j.WriteNumber("exec_ms", Math.Round(totalMs - gateMs, 1));
                if (summary is not null) j.WriteString("summary", summary);
                if (error is not null) j.WriteString("error", error);
                j.WriteEndObject();
            }
            lock (_w) _w.WriteLine(Encoding.UTF8.GetString(ms.ToArray()));
        }
        catch { }
    }
}
