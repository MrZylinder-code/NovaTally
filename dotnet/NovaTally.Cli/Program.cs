// NovaTally.Cli – Werkzeug für tools/parity.py: gibt die Auswertungen einer Datenbank als JSON aus und ändert sie
// auf Wunsch (Demo-Daten, typische Bearbeitungen), damit Python dieselbe Datei danach lesen und vergleichen kann.
//
//   NovaTally.Cli dump    <db> --now <unix>   Auswertungen als JSON (stdout)
//   NovaTally.Cli demo    <db> --now <unix>   Demo-Daten (C#-Zufall) + laufende Sitzung
//   NovaTally.Cli edit    <db> --now <unix>   typische Änderungen wie in der Oberfläche (zusammenführen, nachtragen …)
//   NovaTally.Cli migrate <db>                nur öffnen (ergänzt ältere Schema-Stände) und schließen
//   NovaTally.Cli library <json>              Bibliotheks-Parser auf Beispieldateien anwenden (für parity.py)
//   NovaTally.Cli tracker <json>              Prozess-Schnappschüsse am Tracker abspielen (für parity.py)
//   NovaTally.Cli serve [--demo] [--headless] [--port N]
//                                             Server und Oberfläche wie `NovaTally.pyw` (ohne Tray/Fenster/Tracker)
//
// Zeiten in lokaler Zeit des Rechners (unter Linux aus TZ, wie Python).
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;

if (args.Length >= 1 && args[0] == "serve")
    return NovaTally.Cli.ServeCommand.Run(args[1..]);
if (args.Length >= 2 && args[0] == "tracker")
    return NovaTally.Cli.TrackerCommand.Run(args[1]);
if (args.Length >= 2 && args[0] == "library")
    return NovaTally.Cli.LibraryCommand.Run(args[1]);
if (args.Length < 2)
{
    Console.Error.WriteLine("Aufruf: NovaTally.Cli dump|demo|edit|migrate <db> [--now <unix>]");
    return 2;
}
string command = args[0], path = args[1];
double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
for (int i = 2; i + 1 < args.Length; i++)
    if (args[i] == "--now")
        now = double.Parse(args[i + 1], CultureInfo.InvariantCulture);

using var db = new Database(path);
switch (command)
{
    case "dump":
        Console.Out.Write(Dump(db, now).ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        return 0;
    case "demo":
        Demo.Fill(db, now);
        Demo.StartRunning(db, now);
        return 0;
    case "edit":
        Edit(db, now);
        return 0;
    case "migrate":
        return 0;
    default:
        Console.Error.WriteLine($"Unbekannter Befehl: {command}");
        return 2;
}

static JsonObject Dump(Database db, double now)
{
    var overview = new JsonObject();
    foreach (var range in new[] { "7", "30", "90", "365", "all", "unsinn" })
        overview[range] = Stats.Overview(db, range, now);
    var details = new JsonObject();
    var ids = db.All("SELECT id FROM games ORDER BY id", r => r.GetInt64(0));
    foreach (var id in ids.Append(ids.Count == 0 ? 1 : ids.Max() + 1))  // jedes Spiel, auch zusammengeführte, und eins, das fehlt
        details[id.ToString(CultureInfo.InvariantCulture)] = Stats.GameDetail(db, id, now);
    var (running, last) = Stats.StatusRunning(db, now);
    var review = Stats.WeeklyReview(db, now);
    var week = review["week"]!.GetValue<string>();
    var backups = new JsonArray(Backup.ListBackups(db).Select(b => (JsonNode?)new JsonObject
    {
        ["name"] = b.Name, ["time"] = Stats.Round(b.Time), ["size"] = b.Size, ["reason"] = b.Reason,
    }).ToArray());
    return new JsonObject
    {
        ["overview"] = overview,
        ["games_list"] = Stats.GamesList(db, now),
        ["game_detail"] = details,
        ["sessions_list"] = Stats.SessionsList(db, 300, now),
        ["sessions_list_5"] = Stats.SessionsList(db, 5, now),
        ["status_running"] = new JsonObject { ["running"] = running, ["last"] = last },
        ["weekly_review"] = review,
        ["weekly_due"] = new JsonObject
        {
            ["nie"] = Stats.WeeklyDue(review, null),
            ["diese"] = Stats.WeeklyDue(review, week),
            ["alt"] = Stats.WeeklyDue(review, "2000-01-01"),
            ["aus"] = Stats.WeeklyDue(review, null, enabled: false),
        },
        ["color_slots_db"] = new JsonObject(Stats.ColorSlotsDb(db)
            .Select(kv => KeyValuePair.Create(kv.Key.ToString(CultureInfo.InvariantCulture), (JsonNode?)kv.Value))),
        ["backups"] = backups,
        ["backup_due"] = new JsonArray(Backup.Due(db, now), Backup.Due(db, now + 86400)),
        ["prior_info"] = PriorInfoJson(db.PriorInfo("steam")),
        ["settings"] = new JsonObject
        {
            ["theme"] = db.GetSettingJson("theme"),
            ["auto_excluded"] = db.GetSettingJson("auto_excluded"),
            ["only_exe_defaults"] = db.GetSettingJson("only_exe_defaults"),
        },
    };
}

static JsonObject PriorInfoJson(PriorInfo p) => new() { ["count"] = p.Count, ["last"] = p.Last };

// Typische Änderungen, wie sie Tracker und Oberfläche machen – Python muss die Datei danach ohne Fehler lesen.
static void Edit(Database db, double now)
{
    var lt = LocalTime.System;
    double Local(int y, int mo, int d, int h, int mi = 0) => lt.ToUnix(new DateTime(y, mo, d, h, mi, 0));

    var bg3 = db.GameByKey("steam:1086940") ?? db.GetOrCreateGame("steam:1086940", "Baldur's Gate 3", "steam", "1086940");
    var elden = db.GameByKey("steam:1245620") ?? db.GetOrCreateGame("steam:1245620", "ELDEN RING", "steam", "1245620");
    db.MergeGames(elden.Id, bg3.Id);

    // Nachgetragen: Nächte über die Zeitumstellungen (Ende Oktober 2025, Ende März 2026)
    var satis = db.GetOrCreateGame("steam:526870", "Satisfactory", "steam", "526870");
    db.AddSession(satis.Id, Local(2025, 10, 25, 23), Local(2025, 10, 26, 4));
    db.AddSession(satis.Id, Local(2026, 3, 28, 23, 30), Local(2026, 3, 29, 3, 30));
    long late = db.AddSession(satis.Id, now - 3 * 86400, now - 3 * 86400 + 5400);
    db.UpdateSession(late, now - 3 * 86400 - 600, now - 3 * 86400 + 4000);
    long gone = db.AddSession(satis.Id, now - 5 * 86400, now - 5 * 86400 + 100);
    db.DeleteSession(gone);

    var fortnite = db.GameByKey("epic:fortnite");
    if (fortnite is not null)
        db.SetIgnored(fortnite.Id, true);
    db.RenameGame(satis.Id, "Satisfactory (umbenannt)");
    db.SetOnlyExe(satis.Id, "FactoryGame.exe");
    db.RecordExe("steam:526870", "FactoryGame.exe", "FactoryGame.exe", now - 3600);
    db.SetArtVersion(satis.Id, "icon_v", 4);
    db.SetArtVersion(satis.Id, "cover_v", 2);
    var manual = db.AddManualGame(OperatingSystem.IsWindows() ? @"C:\Spiele\Eigen\Spiel.exe" : "/spiele/eigen/Spiel.exe", "Eigenes Spiel");
    db.AddSession(manual.Id, now - 2 * 86400, now - 2 * 86400 + 2700);
    db.ImportPriorTimes("steam", new Dictionary<string, long>
    {
        ["steam:730"] = 900 * 3600, ["steam:1086940"] = 500 * 3600, ["steam:1245620"] = 80 * 3600, ["steam:440"] = 3600,
    }, now);
    db.SetSetting("theme", "dark");
    db.AutoExclude(["steam:431960", "folder:demo-forza"]);
    db.ApplyOnlyExeDefaults();
    Backup.MakeBackup(db, "vor-zusammenfuehren", now);
    Backup.MakeBackup(db, "", now - 86400);
}
