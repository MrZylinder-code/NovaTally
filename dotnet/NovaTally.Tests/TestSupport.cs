using NovaTally.Core;
using NovaTally.Core.Data;

namespace NovaTally.Tests;

/// <summary>Gemeinsame Hilfen: feste Zeitzone Europe/Berlin (unabhängig vom Rechner) und temporäre Datenbanken.</summary>
public static class T
{
    /// <summary>JSON-Zahl als double – ganze Werte schreibt die API als ganze Zahl (wie Python).</summary>
    public static double D(System.Text.Json.Nodes.JsonNode? n) =>
        double.Parse(n!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    public static readonly TimeZoneInfo BerlinZone = FindBerlin();

    public static readonly LocalTime Berlin = new(BerlinZone);

    private static TimeZoneInfo FindBerlin()
    {
        foreach (var id in new[] { "Europe/Berlin", "W. Europe Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
        }
        throw new InvalidOperationException("Zeitzone Europe/Berlin nicht gefunden");
    }

    /// <summary>Wie <c>ts()</c> in den Python-Tests: lokale Zeit (Berlin) → Unix-Sekunden.</summary>
    public static double Ts(int y, int mo, int d, int h = 0, int mi = 0) => Berlin.ToUnix(new DateTime(y, mo, d, h, mi, 0));

    public static long L(double x) => (long)x;
}

/// <summary>Temporärer Ordner mit einer Datenbank darin; räumt beim Dispose auf.</summary>
public sealed class TempDb : IDisposable
{
    public TempDb(string name = "t.db")
    {
        Dir = Path.Combine(Path.GetTempPath(), "novatally-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
        Db = new Database(Path.Combine(Dir, name));
    }

    public string Dir { get; }
    public Database Db { get; private set; }

    public Database Reopen()
    {
        Db.Close();
        Db = new Database(Db.Path);
        return Db;
    }

    public void Dispose()
    {
        Db.Close();
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
