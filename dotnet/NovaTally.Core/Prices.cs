using System.Text.Json.Nodes;

namespace NovaTally.Core;

/// <summary>Kosten pro Stunde: Kaufpreis eines Spiels geteilt durch die Spielzeit (2.2).
///
/// Gerechnet wird mit der ganzen bekannten Spielzeit: NovaTally-Zeit plus die übernommene Zeit von vorher (Steam) –
/// der Preis wurde einmal bezahlt, egal wann gespielt wurde. Unter einer Stunde gibt es keinen Wert (ein Spiel für
/// 60 € nach zehn Minuten wären 360 €/Stunde – das sagt nichts), außer das Spiel war kostenlos.</summary>
public static class Prices
{
    /// <summary>Höchstpreis: Tippfehler wie 59999 statt 59,99 sollen nicht durchgehen.</summary>
    public const long MaxCents = 10_000_00;

    /// <summary>Ab so viel Spielzeit gibt es einen Wert pro Stunde.</summary>
    public const long MinSeconds = 3600;

    /// <summary>Euro pro Stunde, auf Cent gerundet; null ohne Preis oder unter <see cref="MinSeconds"/>.</summary>
    public static double? PerHour(long? cents, double seconds)
    {
        if (cents is not long c)
            return null;
        if (c == 0)
            return 0;
        if (seconds < MinSeconds)
            return null;
        return Math.Round(c / (seconds / 3600.0), MidpointRounding.AwayFromZero) / 100.0;
    }

    /// <summary>Preis in Euro für JSON (null: nicht gesetzt).</summary>
    public static JsonNode? Euro(long? cents) => cents is long c ? Stats.Num(c / 100.0) : null;

    /// <summary>Felder für Spieleliste und Spielseite: <c>price</c>, <c>price_per_hour</c>, <c>price_seconds</c>
    /// (Spielzeit, auf die sich der Wert bezieht).</summary>
    public static void Fill(JsonObject info, long? cents, double seconds)
    {
        info["price"] = Euro(cents);
        info["price_per_hour"] = PerHour(cents, seconds) is double v ? Stats.Num(v) : null;
        info["price_seconds"] = Stats.Round(seconds);
    }
}
