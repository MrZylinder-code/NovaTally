namespace NovaTally.Core.Data;

/// <summary>Eine Zeile aus <c>games</c> (alle Spalten nach der Migration).</summary>
public sealed record Game
{
    public long Id { get; init; }
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Source { get; init; } = "";
    public string? Appid { get; init; }
    public string? Path { get; init; }
    public bool Ignored { get; init; }
    public long Created { get; init; }
    /// <summary>Nur dieses Programm (Dateiname, klein) zählt als Spielzeit – null: alle Programme im Spielordner.</summary>
    public string? OnlyExe { get; init; }
    /// <summary>Versionen der Logos (art.py) – null: kein Bild.</summary>
    public long? IconV { get; init; }
    public long? CoverV { get; init; }
    /// <summary>Zusammengeführt in dieses Spiel (null: eigenständig).</summary>
    public long? MergedInto { get; init; }
}

/// <summary>Eine Zeile aus <c>sessions</c>. Zeiten in Unix-Sekunden (INTEGER wie in Python).</summary>
public sealed record Session(long Id, long GameId, long Start, long End, bool Open);

/// <summary>Sitzung mit Spielinfos (<c>all_sessions</c>, <c>recent_sessions</c>, <c>open_sessions</c>, …).</summary>
public sealed record SessionInfo
{
    public long Id { get; init; }
    public long GameId { get; init; }
    public long Start { get; init; }
    public long End { get; init; }
    public bool Open { get; init; }
    public string Name { get; init; } = "";
    public string? Appid { get; init; }
    public string Source { get; init; } = "";
    public long? IconV { get; init; }
    public long? CoverV { get; init; }
    public bool Ignored { get; init; }
}

/// <summary>Ein Programm, das bei einem Spiel lief (<c>game_exes</c>).</summary>
public sealed record GameExe(string Exe, string? Display, long? LastSeen);

/// <summary>Vorher gespielt (z. B. Steam) für ein Spiel samt zusammengeführter Einträge.</summary>
public sealed record PriorDetail(long Seconds, long? Imported);

/// <summary>Stand einer Quelle für „vorher gespielt“.</summary>
public sealed record PriorInfo(long Count, long? Last);

/// <summary>Ergebnis von <see cref="Database.ImportPriorTimes"/>.</summary>
public sealed record PriorImportResult(int Apps, int Stored, int Known);

/// <summary>Status eines Spiels (<c>game_status</c>); <see cref="Finished"/> nur bei „durchgespielt“.</summary>
public sealed record GameStatusInfo(string Status, string? Finished);

/// <summary>Wochenlimit und -ziel eines Spiels in Sekunden (<c>game_goals</c>); null: keins.</summary>
public sealed record GameGoals(long? Limit, long? Goal);

/// <summary>Spiel, das der Import von „vorher gespielt“ anlegt; <see cref="NameKnown"/>: Name aus Bibliothek oder
/// Steam-Cache (sonst Ausweichname, der beim nächsten Import ersetzt wird).</summary>
public sealed record ImportedGame(string Key, string Name, string? Appid, bool NameKnown);
