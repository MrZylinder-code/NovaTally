using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Desktop;

namespace NovaTally.Tests;

/// <summary>Tooltip, Pausen-Erinnerung und Tray-Symbol (übertragen aus test_komfort.py: TooltipTest, TrayKlasseTest,
/// PausenErinnerungTest) sowie die Fensterlogik (test_window.py, FensterTest).</summary>
public sealed class TrayTests : IDisposable
{
    private const double Now = 1_800_000_000;
    private readonly TempDb _t = new();

    private Database Db => _t.Db;

    public void Dispose() => _t.Dispose();

    private static SessionInfo S(string name, double start, long id = 1) => new() { Id = id, Name = name, Start = (long)start };

    private static string Tip(params SessionInfo[] run) => TrayText.TooltipText(run, false, Now);

    [Fact]
    public void Tooltip_kein_spiel() => Assert.Equal("NovaTally – Tracking aktiv", Tip());

    [Fact]
    public void Tooltip_ein_spiel() =>
        Assert.Equal("NovaTally – Path of Exile (1 h 12 min)", Tip(S("Path of Exile", Now - (72 * 60 + 30))));

    [Fact]
    public void Tooltip_kurze_und_volle_stunden()
    {
        Assert.Equal("NovaTally – A (< 1 min)", Tip(S("A", Now - 20)));
        Assert.Equal("NovaTally – A (12 min)", Tip(S("A", Now - 12 * 60)));
        Assert.Equal("NovaTally – A (2 h)", Tip(S("A", Now - 7200)));
    }

    [Fact]
    public void Tooltip_zwei_spiele_laengstes_plus_eins()
    {
        Assert.Equal("NovaTally – Lang (1 h) +1", Tip(S("Kurz", Now - 600), S("Lang", Now - 3600)));
        Assert.Equal("NovaTally – Lang (1 h) +2", Tip(S("Kurz", Now - 600), S("Lang", Now - 3600), S("Dritt", Now - 60)));
        Assert.Equal("NovaTally – A (1 h) +1", Tip(S("B", Now - 3600), S("A", Now - 3600)));  // gleich lang: nach Name
    }

    [Fact]
    public void Tooltip_pausiert_und_abgeschaltet()
    {
        var run = new[] { S("Path of Exile", Now - 600) };
        Assert.Equal("NovaTally – pausiert", TrayText.TooltipText(run, true, Now));
        Assert.Equal("NovaTally – Tracking aktiv", TrayText.TooltipText(run, false, Now, showGame: false));
        Assert.Equal("NovaTally – Spiel (10 min)", Tip(S("", Now - 600)));
    }

    [Fact]
    public void Ueberlanger_name_wird_gekuerzt()
    {
        var text = Tip(S(string.Concat(Enumerable.Repeat("Sehr langer Spielname ", 10)), Now - 3720), S("B", Now));
        Assert.True(text.Length <= TrayText.TooltipMax);
        Assert.StartsWith("NovaTally – Sehr langer Spielname", text);
        Assert.EndsWith("… (1 h 2 min) +1", text);
        Assert.DoesNotContain(" …", text);  // Leerzeichen vor „…“ entfernt
    }

    [Fact]
    public void Ueberlanger_name_mit_emoji_zaehlt_utf16()
    {
        // Zeichen außerhalb der BMP belegen unter Windows zwei UTF-16-Einheiten – nie halbiert
        var text = Tip(S(string.Concat(Enumerable.Repeat("🎮", 200)), Now - 60));
        Assert.True(text.Length <= TrayText.TooltipMax);
        Assert.EndsWith("… (1 min)", text);
        Assert.DoesNotContain(text, c => char.IsSurrogate(c) && !text.EnumerateRunes().Any());
        Assert.Equal(text, new string(text.EnumerateRunes().SelectMany(r => r.ToString()).ToArray()));
        Assert.True(text.Normalize() is not null && !text.Contains('�'));
    }

    [Fact]
    public void Gleiche_kuerzung_wie_python()
    {
        // mit tray._fit nachgerechnet: Python kürzt nach Codepunkten, zählt aber UTF-16
        Assert.Equal("NovaTally – 🎮🎮…X", TrayText.Fit("NovaTally – ", "🎮🎮🎮🎮", "X", 19));
        Assert.Equal("ab…X", TrayText.Fit("", "ab  cd", "X", 5));  // Leerraum vor „…“ fällt weg
        Assert.Equal("abc", TrayText.Fit("", "abc", "", 3));
    }

    // ------------------------------------------------------------ Pausen-Erinnerung
    [Fact]
    public void Ausloeselogik()
    {
        Assert.False(TrayText.BreakDue(10 * 3600, 0, false));      // aus
        Assert.False(TrayText.BreakDue(2 * 3600 - 1, 2, false));   // knapp darunter
        Assert.True(TrayText.BreakDue(2 * 3600, 2, false));        // Schwelle erreicht
        Assert.False(TrayText.BreakDue(5 * 3600, 2, true));        // schon erinnert
    }

    [Fact]
    public void Einstellung_wird_geprueft()
    {
        Assert.Equal(0, TrayText.BreakHours(null));
        Assert.Equal(0, TrayText.BreakHours(System.Text.Json.Nodes.JsonValue.Create(true)));
        Assert.Equal(0, TrayText.BreakHours(System.Text.Json.Nodes.JsonValue.Create(7)));
        Assert.Equal(0, TrayText.BreakHours(System.Text.Json.Nodes.JsonValue.Create("2")));
        Assert.Equal(0, TrayText.BreakHours(System.Text.Json.Nodes.JsonNode.Parse("2.0")));
        Assert.Equal(3, TrayText.BreakHours(System.Text.Json.Nodes.JsonValue.Create(3)));
        Assert.Equal(3, TrayText.BreakHours(System.Text.Json.Nodes.JsonNode.Parse("3")));
    }

    [Fact]
    public void Einmal_pro_sitzung_und_schwelle()
    {
        var r = new BreakReminder();
        var run = new[] { S("A", Now - 3600) };
        Assert.Single(r.Check(run, 1, Now));
        Assert.Empty(r.Check(run, 1, Now + 30));
        Assert.Empty(r.Check(run, 1, Now + 3600));      // auch nach 2 h nicht erneut
        Assert.Single(r.Check(run, 2, Now + 3600));     // neue Schwelle: einmal
        Assert.Empty(r.Check(run, 2, Now + 3700));
    }

    [Fact]
    public void Mehrere_spiele_und_vergessen()
    {
        var r = new BreakReminder();
        var run = new[] { S("A", Now - 4000, 1), S("B", Now - 100, 2) };
        Assert.Equal(["Du spielst „A“ seit 1 h 6 min. Zeit für eine kurze Pause?"], r.Check(run, 1, Now));
        Assert.Single(r.Check(run, 1, Now + 3500));     // jetzt auch B
        r.Check([], 1, Now + 3600);                     // beide beendet
        Assert.Empty(r.Done);
    }

    [Fact]
    public void Langer_name_passt_in_die_benachrichtigung()
    {
        var text = TrayText.BreakText(new string('X', 400), 3600);
        Assert.True(text.Length <= TrayText.NotifyMax);
        Assert.EndsWith("…“ seit 1 h. Zeit für eine kurze Pause?", text);
        Assert.Equal("Du spielst „ein Spiel“ seit 2 h. Zeit für eine kurze Pause?", TrayText.BreakText(null, 7200));
    }

    // ------------------------------------------------------------ Tray-Modell (TrayKlasseTest)
    [Fact]
    public void Tooltip_folgt_dem_laufenden_spiel()
    {
        var m = new TrayModel(Db, () => Now);
        Assert.Equal("NovaTally – Tracking aktiv", m.Title());
        var g = Db.GetOrCreateGame("steam:1", "Path of Exile", "steam", "1");
        Db.StartSession(g.Id, Now - 4320);
        Assert.Equal("NovaTally – Path of Exile (1 h 12 min)", m.Tick(Now).Title);
        Db.SetSetting("tray_show_game", false);
        Assert.Equal("NovaTally – Tracking aktiv", m.Tick(Now).Title);
        Db.SetSetting("paused", true);
        Assert.Equal("NovaTally – pausiert", m.Tick(Now).Title);
        Assert.True(m.Paused);
        m.TogglePause();
        Assert.False(m.Paused);
        Assert.False(Db.GetSetting("paused", true));
    }

    [Fact]
    public void Pausen_erinnerung_einmal_pro_sitzung()
    {
        var m = new TrayModel(Db, () => Now);
        var notes = new List<string>();
        var g = Db.GetOrCreateGame("steam:1", "Path of Exile", "steam", "1");
        long sid = Db.StartSession(g.Id, Now - 3 * 3600);
        notes.AddRange(m.Tick(Now).Notes);
        Assert.Empty(notes);  // Standard: aus
        Db.SetSetting("break_reminder_hours", 2);
        for (int i = 0; i < 5; i++)  // viele Ticks – nur eine Benachrichtigung
            notes.AddRange(m.Tick(Now + i * 30).Notes);
        Assert.Equal(["Du spielst „Path of Exile“ seit 3 h. Zeit für eine kurze Pause?"], notes);
        Db.EndSession(sid, Now + 200);
        notes.AddRange(m.Tick(Now + 230).Notes);
        Db.StartSession(g.Id, Now + 300);  // neue Sitzung: erst nach 2 h wieder
        notes.AddRange(m.Tick(Now + 300 + 7199).Notes);
        Assert.Single(notes);
        notes.AddRange(m.Tick(Now + 300 + 7200).Notes);
        Assert.Equal(2, notes.Count);
    }

    [Fact]
    public void Pausiert_keine_erinnerung()
    {
        var m = new TrayModel(Db, () => Now);
        var g = Db.GetOrCreateGame("steam:1", "Path of Exile", "steam", "1");
        Db.StartSession(g.Id, Now - 5 * 3600);
        Db.SetSetting("break_reminder_hours", 1);
        Db.SetSetting("paused", true);
        Assert.Empty(m.Tick(Now).Notes);
    }

    [Fact]
    public void Hinweis_beim_ersten_verstecken_nur_einmal()
    {
        var m = new TrayModel(Db);
        Assert.Equal(TrayText.HideHint, m.FirstHideHint());
        Assert.Null(m.FirstHideHint());
        Assert.Null(new TrayModel(Db).FirstHideHint());  // auch nach einem Neustart nicht wieder
        Assert.Contains("Beenden", TrayText.HideHint);
    }

    // ------------------------------------------------------------ Symbol (draw_icon)
    [Theory]
    [InlineData(false, 16)]
    [InlineData(false, 64)]
    [InlineData(true, 32)]
    public void Symbol_normal_und_pausiert(bool paused, int size)
    {
        var px = TrayIconArt.Draw(paused, size);
        Assert.Equal(size * size * 4, px.Length);
        (byte R, byte G, byte B, byte A) At(double x, double y)
        {
            int i = ((int)(y * size) * size + (int)(x * size)) * 4;
            return (px[i], px[i + 1], px[i + 2], px[i + 3]);
        }
        Assert.Equal(0, At(0, 0).A);                         // Ecke durchsichtig (abgerundet)
        Assert.Equal(255, At(0.5, 0.1).A);                   // Fläche deckend
        var ring = At(0.5, 0.235);                            // weißer Ring oben (bei 16 px kantengeglättet)
        var bg = At(0.5, 0.1);
        Assert.True(size < 32 ? ring.R > bg.R + 100 : ring.R > 230 && ring.G > 230 && ring.B > 230, ring.ToString());
        if (paused)
        {
            Assert.True(Math.Abs(bg.R - bg.B) < 12 && bg.R < 130, bg.ToString());   // grau
            var bar = At(0.43, 0.5);
            Assert.True(bar.R > 230, "Pause-Balken");
            var gap = At(0.5, 0.5);
            Assert.True(gap.R < 130, "zwischen den Balken");
        }
        else
        {
            Assert.True(bg.B > 200 && bg.R < 80, bg.ToString());                     // blau
            var play = At(0.48, 0.5);
            Assert.True(play.R > 230, "Play-Zeichen");
            Assert.True(At(0.40, 0.5).R < 130, "links vom Dreieck");
        }
    }

    // ------------------------------------------------------------ Fenster
    [Fact]
    public void Novatally_fenster_erkennen()
    {
        Assert.True(TrayText.IsAppWindow("NovaTally", "Chrome_WidgetWin_1"));
        Assert.True(TrayText.IsAppWindow("NovaTally - Microsoft Edge", "Chrome_WidgetWin_1"));
        Assert.False(TrayText.IsAppWindow("NovaTally", "CabinetWClass"));  // Explorer-Ordner namens NovaTally
        Assert.False(TrayText.IsAppWindow("NovaTallyX", "Chrome_WidgetWin_1"));
        Assert.False(TrayText.IsAppWindow("GitHub - NovaTally", "Chrome_WidgetWin_1"));
        // Fenster ohne Zugriff (Titel aus app.js): nicht nach vorn holen
        Assert.False(TrayText.IsAppWindow("Kein Zugriff – NovaTally", "Chrome_WidgetWin_1"));
        Assert.False(TrayText.IsAppWindow("Kein Zugriff – NovaTally - Microsoft Edge", "Chrome_WidgetWin_1"));
    }

    [Fact]
    public void Schliessen_versteckt_nur_herunterfahren_blockiert_nie()
    {
        var w = new WindowCloseLogic();
        Assert.Equal(WindowCloseAction.Hide, w.OnClosing(shuttingDown: false));
        Assert.True(w.FirstHide);
        Assert.Equal(WindowCloseAction.Hide, w.OnClosing(shuttingDown: false));
        Assert.False(w.FirstHide);  // Hinweis nur beim ersten Mal
        Assert.Equal(WindowCloseAction.CloseForShutdown, w.OnClosing(shuttingDown: true));
        Assert.True(w.Quitting);
        Assert.Equal(WindowCloseAction.Close, w.OnClosing(shuttingDown: false));  // danach schließt es wirklich

        var q = new WindowCloseLogic();
        q.Quit();  // Tray → Beenden
        Assert.Equal(WindowCloseAction.Close, q.OnClosing(shuttingDown: false));
    }

    [Theory]
    [InlineData(null, 300)]
    [InlineData("", 300)]
    [InlineData("abc", 300)]
    [InlineData("0", 300)]
    [InlineData("-5", 300)]
    [InlineData("5", 5)]
    [InlineData("120", 120)]
    public void WebView_wird_nach_Wartezeit_freigegeben(string? env, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), WebViewRelease.Delay(env));
    }

    [Fact]
    public void Nach_Freigabe_oeffnet_die_zuletzt_offene_Seite()
    {
        const string Base = "http://127.0.0.1:47815/";
        Assert.Equal(Base + "#/game/12", WebViewRelease.ResumeUrl(Base + "#/game/12", Base));
        Assert.Equal(Base, WebViewRelease.ResumeUrl(null, Base));
        Assert.Equal(Base, WebViewRelease.ResumeUrl("about:blank", Base));
        Assert.Equal(Base, WebViewRelease.ResumeUrl("https://github.com/", Base));
        // mit Zugriffsschlüssel: immer über den Einstieg, die zuletzt offene Ansicht hängt hinten an
        const string Entry = Base + "?t=abc";
        Assert.Equal(Entry + "#/game/12", WebViewRelease.ResumeUrl(Base + "#/game/12", Base, Entry));
        Assert.Equal(Entry, WebViewRelease.ResumeUrl(Base, Base, Entry));
        Assert.Equal(Entry, WebViewRelease.ResumeUrl(null, Base, Entry));
        Assert.Equal(Entry, WebViewRelease.ResumeUrl("https://github.com/#/x", Base, Entry));
    }
}
