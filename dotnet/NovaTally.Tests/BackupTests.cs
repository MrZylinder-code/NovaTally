using Microsoft.Data.Sqlite;
using NovaTally.Core;
using NovaTally.Core.Data;

namespace NovaTally.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly TempDb _t = new("novatally.db");
    private Database Db => _t.Db;
    private static readonly double Jetzt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public void Dispose() => _t.Dispose();

    [Fact]
    public void Sicherung_ist_vollstaendige_datenbank()
    {
        Assert.Null(Backup.RunIfDue(Db));  // leer: nichts zu sichern
        Demo.Fill(Db);
        var path = Backup.RunIfDue(Db);
        Assert.True(path is not null && File.Exists(path));
        Assert.Equal(Path.Combine(_t.Dir, "backups"), Path.GetDirectoryName(path));
        using (var con = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sessions";
            Assert.Equal(Db.SessionCount(), (long)cmd.ExecuteScalar()!);
        }
        Assert.False(Backup.Due(Db));  // heute schon gesichert
        Assert.True(Backup.Due(Db, Jetzt + 86400));
        Assert.Null(Backup.RunIfDue(Db));
    }

    [Fact]
    public void Alte_sicherungen_werden_aufgeraeumt()
    {
        Demo.Fill(Db);
        double start = Jetzt - 30 * 86400;
        for (int i = 0; i < 20; i++)
            Backup.MakeBackup(Db, now: start + i * 86400, keep: 5);
        var items = Backup.ListBackups(Db);
        Assert.Equal(5, items.Count);
        Assert.InRange(items[0].Time, start + 19 * 86400 - 1, start + 19 * 86400 + 1);
        Assert.All(items, b => Assert.Equal("", b.Reason));
        Assert.True(items.Zip(items.Skip(1)).All(p => p.First.Time > p.Second.Time));  // neueste zuerst
        Assert.All(items, b => Assert.True(b.Size > 0));
        // Zwei Sicherungen in derselben Sekunde überschreiben sich nicht
        var a = Backup.MakeBackup(Db, "manuell", start, 50);
        var b2 = Backup.MakeBackup(Db, "manuell", start, 50);
        Assert.NotEqual(a, b2);
        Assert.EndsWith("-manuell-2.db", b2);
        Assert.Equal(2, Backup.ListBackups(Db).Count(x => x.Reason == "manuell"));
    }

    [Fact]
    public void Viele_zusammenfuehrungen_verdraengen_keine_taeglichen()
    {
        Demo.Fill(Db);
        double start = Jetzt - 30 * 86400;
        for (int i = 0; i < 3; i++)
            Backup.MakeBackup(Db, now: start + i * 86400, keep: 5);
        for (int i = 0; i < 20; i++)
            Backup.MakeBackup(Db, "vor-zusammenfuehren", start + 10 * 86400 + i, 5);
        var items = Backup.ListBackups(Db);
        Assert.Equal(3, items.Count(b => b.Reason == ""));
        Assert.Equal(5, items.Count(b => b.Reason == "vor-zusammenfuehren"));
    }

    [Fact]
    public void Namen_und_zeit_in_lokaler_zeit()
    {
        var g = Db.GetOrCreateGame("steam:1", "X", "steam");
        Db.AddSession(g.Id, 0, 100);
        double now = T.Ts(2026, 12, 2, 9, 5) + 7;
        var path = Backup.MakeBackup(Db, "Vor dem Zusammenführen!", now, tz: T.Berlin);  // wie Python: nur a-z0-9-
        Assert.Equal("novatally-20261202-090507-vordemzusammenfhren.db", Path.GetFileName(path));
        var info = Assert.Single(Backup.ListBackups(Db, T.Berlin));
        Assert.Equal((now, "vordemzusammenfhren"), (info.Time, info.Reason));
        Assert.Equal((long)now, Db.GetSetting<long>("last_backup", 0));
        Assert.False(Backup.Due(Db, T.Ts(2026, 12, 2, 23, 59), T.Berlin));
        Assert.True(Backup.Due(Db, T.Ts(2026, 12, 3), T.Berlin));
    }

    [Fact]
    public void Fremde_dateien_werden_ignoriert()
    {
        var dir = Backup.BackupDir(Db);
        Assert.Empty(Backup.ListBackups(Db));  // Ordner fehlt noch
        Directory.CreateDirectory(dir);
        foreach (var name in new[] { "notiz.txt", "novatally-20261302-120000.db", "novatally-2026120-120000.db",
                                     "novatally-20261202-120000-.db", "novatally-20261202-120000-Gross.db" })
            File.WriteAllText(Path.Combine(dir, name), "x");
        File.WriteAllText(Path.Combine(dir, "novatally-20261202-120000-3.db"), "x");
        var b = Assert.Single(Backup.ListBackups(Db));
        Assert.Equal(("novatally-20261202-120000-3.db", ""), (b.Name, b.Reason));
    }

    [Fact]
    public void Kaputter_zeitstempel_gilt_als_faellig()
    {
        Db.SetSetting("last_backup", "gestern");
        Assert.True(Backup.Due(Db));
        Db.SetSetting("last_backup", 0);
        Assert.True(Backup.Due(Db));
    }

    [Fact]
    public async Task Taegliche_sicherung_laesst_sich_stoppen()
    {
        using var cts = new CancellationTokenSource();
        var task = Backup.StartDaily(Db, cts.Token);
        cts.Cancel();
        await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(task.IsCompletedSuccessfully);
    }
}
