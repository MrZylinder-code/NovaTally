using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NovaTally.Core.Data;
using NovaTally.Core.Library;

namespace NovaTally.Core.Desktop;

/// <summary>Texte am Tray-Symbol wie in <c>novatally/tray.py</c>: Tooltip, Pausen-Erinnerung, Hinweise.
/// Ohne Windows testbar; die WinForms-Hülle in <c>NovaTally.App</c> zeigt sie nur an.</summary>
public static class TrayText
{
    /// <summary>Windows: <c>szTip</c> hat 128 UTF-16-Zeichen inklusive Nullzeichen.</summary>
    public const int TooltipMax = 127;

    /// <summary>So oft (Sekunden) werden Tooltip und Pausen-Erinnerung aktualisiert.</summary>
    public const int UpdateSeconds = 30;

    /// <summary>Windows: <c>szInfo</c> hat 256 UTF-16-Zeichen.</summary>
    public const int NotifyMax = 255;

    public const string HideHint = "NovaTally zählt im Infobereich weiter. Beenden: Rechtsklick auf das Symbol → Beenden.";

    /// <summary>Kurze Dauer: „&lt; 1 min“, „12 min“, „1 h 12 min“, „2 h“.</summary>
    public static string FmtDuration(double seconds)
    {
        long minutes = (long)Math.Floor(Math.Max(0, seconds) / 60);
        if (minutes < 1)
            return "< 1 min";
        long h = minutes / 60, m = minutes % 60;
        if (h == 0)
            return $"{m} min";
        return m != 0 ? $"{h} h {m} min" : $"{h} h";
    }

    /// <summary>prefix + name + suffix, notfalls mit gekürztem Namen („…“), höchstens <paramref name="limit"/> UTF-16-Zeichen.
    /// C#-Zeichenketten sind UTF-16 – <c>Length</c> zählt also wie Windows.</summary>
    public static string Fit(string prefix, string name, string suffix, int limit = TooltipMax)
    {
        var text = prefix + name + suffix;
        if (text.Length <= limit)
            return text;
        int room = limit - (prefix + suffix).Length - 1;  // 1 für „…“
        var cut = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            if (cut.Length + rune.Utf16SequenceLength > room)
                break;
            cut.Append(rune.ToString());
        }
        var result = prefix + cut.ToString().TrimEnd() + "…" + suffix;
        // Python schneidet zum Schluss nach Codepunkten ab ([:limit])
        var runes = result.EnumerateRunes().Take(limit).Select(r => r.ToString());
        return string.Concat(runes);
    }

    /// <summary>Tooltip am Tray-Symbol. Bei mehreren laufenden Sitzungen zählt die längste, die übrigen als „+n“.</summary>
    public static string TooltipText(IReadOnlyList<SessionInfo> running, bool paused, double now, bool showGame = true)
    {
        if (paused)
            return "NovaTally – pausiert";
        if (running.Count == 0 || !showGame)
            return "NovaTally – Tracking aktiv";
        var first = running.OrderBy(s => s.Start).ThenBy(s => s.Name ?? "", PyStringComparer.Instance).First();
        var more = running.Count > 1 ? $" +{running.Count - 1}" : "";
        var suffix = $" ({FmtDuration(now - first.Start)}){more}";
        return Fit("NovaTally – ", string.IsNullOrEmpty(first.Name) ? "Spiel" : first.Name, suffix);
    }

    /// <summary>Gespeicherte Einstellung → gültige Schwelle in Stunden (Ganzzahl aus <see cref="Config.BreakChoices"/>, sonst 0 = aus).</summary>
    public static int BreakHours(JsonNode? value)
    {
        if (value is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<JsonElement>(out var e))
        {
            var raw = e.GetRawText();
            if (raw.IndexOfAny(['.', 'e', 'E']) < 0 && e.TryGetInt64(out var n) && Config.BreakChoices.Contains((int)Math.Clamp(n, -1, 99)))
                return (int)n;
        }
        else if (value is JsonValue j && j.TryGetValue<int>(out var i) && Config.BreakChoices.Contains(i))
            return i;
        return 0;
    }

    /// <summary>Ist eine Pausen-Erinnerung fällig? Nur wenn eingeschaltet, Schwelle erreicht und noch nicht erinnert.</summary>
    public static bool BreakDue(double sessionSeconds, int thresholdHours, bool reminded) =>
        thresholdHours != 0 && !reminded && sessionSeconds >= thresholdHours * 3600;

    public static string BreakText(string? name, double seconds) =>
        Fit("Du spielst „", string.IsNullOrEmpty(name) ? "ein Spiel" : name,
            $"“ seit {FmtDuration(seconds)}. Zeit für eine kurze Pause?", NotifyMax);

    /// <summary>Ist das ein Browserfenster mit der NovaTally-Oberfläche? (Edge/Chrome: Klasse <c>Chrome_WidgetWin_*</c>)
    /// Ein Fenster ohne Zugriff nennt sich „Kein Zugriff – NovaTally“ (app.js) und zählt deshalb nicht.</summary>
    public static bool IsAppWindow(string title, string className) =>
        className.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)
        && (title == Config.AppName || title.StartsWith(Config.AppName + " ", StringComparison.Ordinal));
}

/// <summary>Merkt sich, für welche Sitzung bei welcher Schwelle schon erinnert wurde – einmal pro Sitzung und Schwelle.</summary>
public sealed class BreakReminder
{
    public HashSet<(long SessionId, int Hours)> Done { get; private set; } = [];

    /// <summary>Hinweistexte, die jetzt fällig sind.</summary>
    public List<string> Check(IReadOnlyList<SessionInfo> running, int thresholdHours, double now)
    {
        var live = running.Select(s => s.Id).ToHashSet();
        Done = Done.Where(k => live.Contains(k.SessionId)).ToHashSet();  // beendete Sitzungen vergessen
        var output = new List<string>();
        foreach (var s in running.OrderBy(s => s.Start))
        {
            var k = (s.Id, thresholdHours);
            if (TrayText.BreakDue(now - s.Start, thresholdHours, Done.Contains(k)))
            {
                Done.Add(k);
                output.Add(TrayText.BreakText(s.Name, now - s.Start));
            }
        }
        return output;
    }
}

/// <summary>Was das Tray-Symbol zeigt (wie die Klasse <c>tray.Tray</c> ohne pystray): Titel, Pause, Erinnerungen.</summary>
public sealed class TrayModel(Database db, Func<double>? clock = null, LocalTime? tz = null)
{
    private readonly Func<double> _clock = clock ?? Database.SystemClock;

    /// <summary>Zeitzone für die Woche der Limits (Tests: Berlin; sonst die des Rechners).</summary>
    public LocalTime? Tz { get; } = tz;

    public BreakReminder Reminder { get; } = new();

    public bool Paused => Py.JsonTruthy(db.GetSettingJson("paused", JsonValue.Create(false)));

    private (bool Paused, IReadOnlyList<SessionInfo> Running) State()
    {
        bool paused = Paused;
        return (paused, paused ? [] : db.OpenSessions());
    }

    private bool ShowGame => Py.JsonTruthy(db.GetSettingJson("tray_show_game", JsonValue.Create(true)));

    public string Title(double? now = null)
    {
        var (paused, running) = State();
        return TrayText.TooltipText(running, paused, now ?? _clock(), ShowGame);
    }

    /// <summary>Tray-Menü „Tracking pausieren“.</summary>
    public void TogglePause() => db.SetSetting("paused", !Paused);

    /// <summary>Regelmäßig (alle <see cref="TrayText.UpdateSeconds"/>): neuer Tooltip und fällige Pausen-Erinnerungen.</summary>
    public (string Title, List<string> Notes) Tick(double? now = null)
    {
        double t = now ?? _clock();
        GameStatuses.ApplyAuto(db, t);  // Backlog/Pausiert → „Spiele ich gerade“ (auch ohne geöffnete Oberfläche)
        var (paused, running) = State();
        var title = TrayText.TooltipText(running, paused, t, ShowGame);
        int hours = TrayText.BreakHours(db.GetSettingJson("break_reminder_hours", JsonValue.Create(0)));
        var notes = Reminder.Check(running, hours, t);
        notes.AddRange(Goals.TrayNotes(db, t, Tz));  // Wochenlimits (Standard aus)
        return (title, notes);
    }

    /// <summary>Erstes Verstecken des Fensters: Hinweistext (nur einmal überhaupt, gemerkt in <c>hide_hint_shown</c>) oder null.</summary>
    public string? FirstHideHint()
    {
        if (Py.JsonTruthy(db.GetSettingJson("hide_hint_shown", JsonValue.Create(false))))
            return null;
        db.SetSetting("hide_hint_shown", true);
        return TrayText.HideHint;
    }
}

public enum WindowCloseAction
{
    /// <summary>Nur verstecken – NovaTally zählt im Infobereich weiter.</summary>
    Hide,

    /// <summary>Wirklich schließen (Tray → Beenden, Neustart nach Update).</summary>
    Close,

    /// <summary>Windows fährt herunter: schließen und NovaTally beenden – nie abbrechen.</summary>
    CloseForShutdown,
}

/// <summary>Was beim Schließen des Fensters passiert (wie <c>window.AppWindow._on_closing</c>): X versteckt nur;
/// beim Beenden schließt es; beim Herunterfahren nie blockieren – sonst meldet Windows „NovaTally verhindert das
/// Herunterfahren“.</summary>
public sealed class WindowCloseLogic
{
    private bool _hiddenOnce;

    public bool Quitting { get; private set; }

    /// <summary>War das letzte Verstecken das erste? (Dann einmal den Hinweis zeigen.)</summary>
    public bool FirstHide { get; private set; }

    public void Quit() => Quitting = true;

    public WindowCloseAction OnClosing(bool shuttingDown)
    {
        FirstHide = false;
        if (Quitting)
            return WindowCloseAction.Close;
        if (shuttingDown)
        {
            Quitting = true;
            return WindowCloseAction.CloseForShutdown;
        }
        FirstHide = !_hiddenOnce;
        _hiddenOnce = true;
        return WindowCloseAction.Hide;
    }
}

/// <summary>Speicher sparen: Ist das Fenster eine Weile versteckt, gibt NovaTally WebView2 frei. Dessen
/// Edge-Prozesse belegen sonst weiter einige hundert MB, obwohl niemand hinsieht. Beim nächsten Öffnen lädt das
/// Fenster neu und zeigt wieder die zuletzt offene Seite.</summary>
public static class WebViewRelease
{
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMinutes(5);

    /// <summary>Umgebungsvariable für Tests (Sekunden), damit der Fenstertest nicht fünf Minuten warten muss.</summary>
    public const string DelayVariable = "NOVATALLY_WEBVIEW_RELEASE_SECONDS";

    /// <summary>Wartezeit bis zur Freigabe: Standard 5 Minuten, sonst ganze Sekunden (mindestens 1) aus
    /// <see cref="DelayVariable"/>.</summary>
    public static TimeSpan Delay(string? seconds) =>
        int.TryParse(seconds, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var s) && s >= 1
            ? TimeSpan.FromSeconds(s)
            : DefaultDelay;

    /// <summary>Adresse für das nächste Öffnen: der Einstieg (<paramref name="entryUrl"/>, mit dem Zugriffsschlüssel –
    /// das neue WebView hat das Cookie des alten nicht mehr) und dazu die zuletzt offene Ansicht (<c>#/…</c>), wenn
    /// sie zu NovaTally gehört.</summary>
    public static string ResumeUrl(string? current, string baseUrl, string? entryUrl = null)
    {
        entryUrl ??= baseUrl;
        if (current is null || !current.StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase))
            return entryUrl;
        int hash = current.IndexOf('#');
        return hash < 0 ? entryUrl : entryUrl + current[hash..];
    }
}
