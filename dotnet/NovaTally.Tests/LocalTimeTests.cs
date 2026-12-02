using NovaTally.Core;

namespace NovaTally.Tests;

/// <summary>Lokale Zeit wie Python – Referenzwerte aus CPython mit TZ=Europe/Berlin.</summary>
public class LocalTimeTests
{
    [Theory]
    [InlineData(2026, 3, 29, 0, 0, 1774738800)]
    [InlineData(2026, 3, 30, 0, 0, 1774821600)]
    [InlineData(2026, 3, 29, 2, 0, 1774746000)]    // gibt es nicht (Sommerzeitbeginn) → wie 3:00 Sommerzeit
    [InlineData(2026, 3, 29, 2, 30, 1774747800)]
    [InlineData(2026, 10, 25, 0, 0, 1792879200)]
    [InlineData(2026, 10, 25, 2, 30, 1792888200)]  // doppelt (Sommerzeitende) → die frühere (fold=0)
    public void Wie_python_timestamp(int y, int mo, int d, int h, int mi, long expected) =>
        Assert.Equal(expected, T.Ts(y, mo, d, h, mi));

    [Fact]
    public void Wochentag_und_iso()
    {
        Assert.Equal(2, LocalTime.Weekday(new DateOnly(2026, 12, 2)));  // Mittwoch
        Assert.Equal(0, LocalTime.Weekday(new DateOnly(2026, 11, 30)));
        Assert.Equal(6, LocalTime.Weekday(new DateOnly(2026, 11, 29)));
        Assert.Equal("2026-03-09", LocalTime.Iso(new DateOnly(2026, 3, 9)));
    }

    [Fact]
    public void Von_unix_zurueck()
    {
        var dt = T.Berlin.FromUnix(1792888200);  // 02:30 Sommerzeit
        Assert.Equal(new DateTime(2026, 10, 25, 2, 30, 0), dt);
        Assert.Equal(new DateTime(2026, 10, 25, 2, 30, 0), T.Berlin.FromUnix(1792888200 + 3600));  // 02:30 Winterzeit
        Assert.Equal(new DateOnly(2026, 10, 24), T.Berlin.DateOf(1792879200 - 1));
    }
}
