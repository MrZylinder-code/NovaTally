using NovaTally.Core;
using NovaTally.Core.Data;

namespace NovaTally.Tests;

[CollectionDefinition("Umgebung", DisableParallelization = true)]
public sealed class UmgebungCollection;

/// <summary>Datenordner und Übernahme der Daten von „Spielzeit“ (ändert Umgebungsvariablen – nicht parallel).</summary>
[Collection("Umgebung")]
public sealed class ConfigTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "novatally-cfg-" + Guid.NewGuid().ToString("N"));
    private readonly string? _before = Environment.GetEnvironmentVariable("NOVATALLY_DATA");

    public ConfigTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("NOVATALLY_DATA", _before);
        try
        {
            Directory.Delete(_tmp, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Eigener_datenordner_per_umgebungsvariable()
    {
        var dir = Path.Combine(_tmp, "daten", "tief");
        Environment.SetEnvironmentVariable("NOVATALLY_DATA", dir);
        Assert.Equal(Path.GetFullPath(dir), Config.DataDir());
        Assert.True(Directory.Exists(dir));
        Assert.Equal(Path.Combine(Path.GetFullPath(dir), "novatally.db"), Config.DbPath());
        Assert.Null(Config.LegacyDataDir());
    }

    [Fact]
    public void Standardordner()
    {
        Environment.SetEnvironmentVariable("NOVATALLY_DATA", null);
        var legacy = Config.LegacyDataDir()!;
        if (OperatingSystem.IsWindows())
            Assert.EndsWith(Path.Combine("NovaTally"), Config.DataDir());
        else
        {
            Assert.EndsWith("novatally", Config.DataDir());
            Assert.EndsWith("spielzeit", legacy);
        }
    }

    [Fact]
    public void Alte_daten_werden_uebernommen()
    {
        string old = Path.Combine(_tmp, "Spielzeit"), neu = Path.Combine(_tmp, "NovaTally");
        Directory.CreateDirectory(old);
        Directory.CreateDirectory(neu);
        using (var db = new Database(Path.Combine(old, "spielzeit.db")))
        {
            var g = db.GetOrCreateGame("steam:1", "Altes Spiel", "steam");
            db.InsertSessions([(g.Id, 1000, 5000)]);
        }
        Assert.True(Config.MigrateLegacyDb(old, neu));
        using (var db2 = new Database(Path.Combine(neu, "novatally.db")))
            Assert.Equal(["Altes Spiel"], db2.AllSessions().Select(s => s.Name));
        Assert.True(File.Exists(Path.Combine(old, "spielzeit.db")));  // Original bleibt als Sicherung
        Assert.False(Config.MigrateLegacyDb(old, neu));                // nie eine vorhandene DB überschreiben
        Assert.False(Config.MigrateLegacyDb(null, neu));
        Assert.False(Config.MigrateLegacyDb(Path.Combine(_tmp, "gibtsnicht"), _tmp));
    }

    [Fact]
    public void Wal_dateien_kommen_mit()
    {
        string old = Path.Combine(_tmp, "alt"), neu = Path.Combine(_tmp, "neu");
        Directory.CreateDirectory(old);
        Directory.CreateDirectory(neu);
        File.WriteAllText(Path.Combine(old, "spielzeit.db"), "db");
        File.WriteAllText(Path.Combine(old, "spielzeit.db-wal"), "wal");
        Assert.True(Config.MigrateLegacyDb(old, neu));
        Assert.Equal("wal", File.ReadAllText(Path.Combine(neu, "novatally.db-wal")));
        Assert.False(File.Exists(Path.Combine(neu, "novatally.db-shm")));
    }

    [Fact]
    public void Feste_werte_wie_python()
    {
        Assert.Equal((5, 30, 60, 600, 47815), (Config.PollSeconds, Config.HeartbeatSeconds, Config.MinSessionSeconds,
                                               Config.LibraryRescanSeconds, Config.Port));
        Assert.Equal([0, 1, 2, 3, 4], Config.BreakChoices);
    }
}
