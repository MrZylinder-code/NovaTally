using System.Text.Json;
using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Library;

namespace NovaTally.Cli;

/// <summary><c>NovaTally.Cli library &lt;spec.json&gt;</c>: wendet die Bibliotheks-Parser auf Beispieldateien an und gibt
/// das Ergebnis als JSON aus – <c>tools/parity.py</c> vergleicht es mit <c>novatally/library.py</c>.
/// Die Spezifikation nennt je Funktion eine Liste von Eingaben (Dateien, Ordner oder Uninstall-Einträge).</summary>
internal static class LibraryCommand
{
    public static int Run(string specPath)
    {
        var spec = JsonNode.Parse(File.ReadAllText(specPath))!.AsObject();
        var lib = new GameLibrary(false, null, env: _ => null);
        var output = new JsonObject();
        IEnumerable<string> Items(string key) =>
            spec[key] is JsonArray a ? a.Select(x => x!.GetValue<string>()) : [];

        output["parse_vdf"] = new JsonArray(Items("parse_vdf")
            .Select(f => (JsonNode?)GameLibrary.ParseVdf(GameLibrary.ReadText(f)).ToJson()).ToArray());
        output["steam_app_playtimes"] = new JsonArray(Items("parse_vdf")
            .Select(f => (JsonNode?)Minutes(GameLibrary.SteamAppPlaytimes(GameLibrary.ParseVdf(GameLibrary.ReadText(f))))).ToArray());
        output["parse_acf"] = new JsonArray(Items("parse_acf")
            .Select(f => (JsonNode?)new JsonObject(GameLibrary.ParseAcf(GameLibrary.ReadText(f))
                .Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)))).ToArray());
        output["parse_libraryfolders"] = new JsonArray(Items("parse_libraryfolders")
            .Select(f => (JsonNode?)new JsonArray(GameLibrary.ParseLibraryFolders(GameLibrary.ReadText(f))
                .Select(x => (JsonNode?)x).ToArray())).ToArray());
        output["steam_games"] = new JsonArray(Items("steam_games").Select(d => (JsonNode?)Entries(lib.SteamGames(d))).ToArray());
        output["steam_playtimes"] = new JsonArray(Items("steam_playtimes")
            .Select(d => lib.SteamPlaytimes(d) is { } m ? (JsonNode?)Minutes(m) : null).ToArray());
        output["epic_games"] = new JsonArray(Items("epic_games").Select(d =>
        {
            try
            {
                return (JsonNode?)Entries(lib.EpicGames(d));
            }
            catch (InvalidOperationException)
            {
                return "Fehler";
            }
        }).ToArray());
        output["subfolder_games"] = new JsonArray(Items("subfolder_games")
            .Select(d => (JsonNode?)Entries(GameLibrary.SubfolderGames(d, "custom"))).ToArray());
        var uninstall = (spec["uninstall_games"] as JsonArray ?? []).Select(e => new UninstallEntry(
            Str(e, "DisplayName"), Str(e, "Publisher"), Str(e, "InstallLocation"), Str(e, "DisplayIcon"))).ToList();
        output["uninstall_games"] = Entries(lib.UninstallGames(uninstall));
        var scanned = lib.Scan(Items("scan").ToList());
        output["scan"] = Entries(scanned);
        output["summarize"] = GameLibrary.Summarize(scanned.Concat(lib.UninstallGames(uninstall)),
                                                    (spec["ignored"] as JsonArray ?? []).Select(x => x!.GetValue<string>()));
        Console.Out.Write(output.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        return 0;
    }

    private static string? Str(JsonNode? e, string key) =>
        e?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static JsonObject Minutes(OrderedDictionary<string, System.Numerics.BigInteger> m) =>
        new(m.Select(kv => KeyValuePair.Create(kv.Key, JsonNode.Parse(kv.Value.ToString()))));  // auch sehr große Zahlen

    private static JsonArray Entries(IEnumerable<LibraryEntry> entries) =>
        new(entries.Select(e => (JsonNode?)new JsonArray(e.Folder, e.Key, e.Name, e.Source, e.Appid)).ToArray());
}
