using System.Diagnostics;

namespace Silhouette.Core;

public static class Log
{
    static readonly object Gate = new();

    public static event Action<string>? Line;
    public static string? FilePath { get; set; }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERROR", msg);
    public static void Trace(string msg) => Write("TRACE", msg, echo: false);

    static void Write(string level, string msg, bool echo = true)
    {
        var line = $"{DateTime.Now:HH:mm:ss} {level,-5} {msg}";
        System.Diagnostics.Trace.WriteLine(line);
        lock (Gate)
        {
            if (FilePath != null)
            {
                try { File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd} {line}{Environment.NewLine}"); }
                catch (IOException) { }
            }
        }
        if (echo) Line?.Invoke(line);
    }
}
