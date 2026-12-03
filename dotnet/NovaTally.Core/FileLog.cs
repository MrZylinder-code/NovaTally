using System.Globalization;
using System.Text;

namespace NovaTally.Core;

/// <summary>Protokoll wie in 1.x: <c>novatally.log</c> im Datenordner, höchstens 1 MB, zwei ältere Dateien
/// (<c>novatally.log.1</c>, <c>.2</c>), Zeilen „2026-12-03 10:00:00,123 INFO novatally: Text“. Fehler beim
/// Schreiben werden verschluckt – das Protokoll darf NovaTally nie aufhalten.</summary>
public sealed class FileLog(string path, long maxBytes = 1_000_000, int backups = 2, TextWriter? echo = null)
{
    private readonly Lock _lock = new();

    public string Path { get; } = path;

    public void Info(string text) => Write("INFO", text, null);

    public void Warning(string text) => Write("WARNING", text, null);

    /// <summary>Text, bei einer Ausnahme als Fehler mit Stapel.</summary>
    public void Log(string text, Exception? e = null) => Write(e is null ? "INFO" : "ERROR", text, e);

    private void Write(string level, string text, Exception? e)
    {
        var now = DateTime.Now;
        var line = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
            .Append(',').Append(now.Millisecond.ToString("000", CultureInfo.InvariantCulture))
            .Append(' ').Append(level).Append(" novatally: ").Append(text);
        if (e is not null)
            line.Append('\n').Append(e);
        line.Append('\n');
        var s = line.ToString();
        lock (_lock)
        {
            try
            {
                echo?.Write(s);
            }
            catch (Exception)
            {
            }
            try
            {
                Rotate(Encoding.UTF8.GetByteCount(s));
                File.AppendAllText(Path, s, new UTF8Encoding(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void Rotate(int incoming)
    {
        var info = new FileInfo(Path);
        if (!info.Exists || info.Length + incoming <= maxBytes)
            return;
        for (int i = backups; i >= 1; i--)
        {
            var src = i == 1 ? Path : $"{Path}.{i - 1}";
            var dst = $"{Path}.{i}";
            if (File.Exists(src))
                File.Move(src, dst, overwrite: true);
        }
    }
}
