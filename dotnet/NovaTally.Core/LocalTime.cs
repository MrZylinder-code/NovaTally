namespace NovaTally.Core;

/// <summary>Lokale Zeit wie Pythons <c>datetime</c> mit naiven (zeitzonenlosen) Werten.
///
/// Wichtig für gleiche Ergebnisse: <c>datetime(...).timestamp()</c> rechnet nicht existierende Uhrzeiten
/// (Sommerzeitbeginn) mit dem Versatz vor der Umstellung und doppelte (Sommerzeitende) als die frühere –
/// <see cref="ToUnix"/> bildet den Algorithmus von CPython (<c>local_to_seconds</c>, fold=0) nach.</summary>
public sealed class LocalTime
{
    public LocalTime(TimeZoneInfo zone) => Zone = zone;

    /// <summary>Zeitzone des Rechners (wie Python: unter Linux aus <c>TZ</c>).</summary>
    public static LocalTime System => new(TimeZoneInfo.Local);

    public TimeZoneInfo Zone { get; }

    /// <summary><c>datetime.fromtimestamp(ts)</c> als naive lokale Zeit (Kind Unspecified).</summary>
    public DateTime FromUnix(double ts)
    {
        // Python rundet auf Mikrosekunden (halbe gerade); für Datum und Stunde reicht das Abschneiden auf Ticks.
        var utc = DateTime.UnixEpoch.AddTicks((long)Math.Floor(ts * TimeSpan.TicksPerSecond));
        return DateTime.SpecifyKind(utc + Zone.GetUtcOffset(utc), DateTimeKind.Unspecified);
    }

    public DateOnly DateOf(double ts) => DateOnly.FromDateTime(FromUnix(ts));

    /// <summary><c>naive_datetime.timestamp()</c> (fold=0).</summary>
    public double ToUnix(DateTime local)
    {
        var whole = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, local.Second);
        long t = (long)(whole - DateTime.UnixEpoch).TotalSeconds;
        long seconds = LocalToSeconds(t);
        return seconds + (local.Ticks - whole.Ticks) / (double)TimeSpan.TicksPerSecond;
    }

    /// <summary>Mitternacht (lokal) des Tages als Unix-Sekunden – <c>stats.midnight_ts</c>.</summary>
    public double Midnight(DateOnly d) => ToUnix(d.ToDateTime(TimeOnly.MinValue));

    private long Local(long u)
    {
        var utc = DateTime.UnixEpoch.AddSeconds(u);
        return u + (long)Zone.GetUtcOffset(utc).TotalSeconds;
    }

    /// <summary>CPython <c>local_to_seconds</c> mit fold=0: t sind die lokalen Felder als „UTC-Sekunden“.</summary>
    private long LocalToSeconds(long t)
    {
        const long maxFoldSeconds = 24 * 3600;
        long a = Local(t) - t;
        long u1 = t - a;
        long t1 = Local(u1);
        long b;
        if (t1 == t)
        {
            long u2early = u1 - maxFoldSeconds;
            b = Local(u2early) - u2early;
            if (a == b)
                return u1;
        }
        else
            b = t1 - u1;
        long u2 = t - b;
        long t2 = Local(u2);
        if (t2 == t)
            return u2;
        if (t1 == t)
            return u1;
        // In der Lücke (Sommerzeitbeginn): fold=0 nimmt den späteren Wert
        return Math.Max(u1, u2);
    }

    /// <summary>Wochentag wie Python <c>date.weekday()</c>: Montag 0 … Sonntag 6.</summary>
    public static int Weekday(DateOnly d) => ((int)d.DayOfWeek + 6) % 7;

    /// <summary>ISO-Datum wie <c>date.isoformat()</c>.</summary>
    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", global::System.Globalization.CultureInfo.InvariantCulture);
}
