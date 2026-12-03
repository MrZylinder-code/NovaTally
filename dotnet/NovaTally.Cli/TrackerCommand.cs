using System.Text.Json.Nodes;
using NovaTally.Core;
using NovaTally.Core.Data;
using NovaTally.Core.Library;
using NovaTally.Core.Tracking;

namespace NovaTally.Cli;

/// <summary><c>NovaTally.Cli tracker &lt;spec.json&gt;</c> – spielt für <c>tools/parity.py</c> eine Folge von
/// Prozess-Schnappschüssen und Zeitpunkten (dazu Aktionen wie Pause, Ausblenden, Zusammenführen) am C#-Tracker ab.
/// Python macht dasselbe mit <c>novatally.tracker.Tracker</c>; danach werden beide Datenbanken verglichen.</summary>
internal static class TrackerCommand
{
    public static int Run(string specPath)
    {
        var spec = JsonNode.Parse(File.ReadAllText(specPath))!.AsObject();
        var entries = spec["entries"]!.AsArray().Select(e =>
        {
            var a = e!.AsArray();
            return new LibraryEntry(S(a[0])!, S(a[1])!, S(a[2])!, S(a[3])!, S(a[4]));
        }).ToList();
        using var db = new Database(S(spec["db"])!);
        double clock = 0;
        db.Clock = () => clock;
        var src = new Source();
        var tracker = new Tracker(db, src, scan: _ => entries, clock: () => clock);
        foreach (var node in spec["steps"]!.AsArray())
        {
            var step = node!.AsObject();
            if (step["t"] is { } t)
                clock = t.GetValue<double>();
            if (step["procs"] is JsonArray procs)
                src.Procs = procs.Select(p =>
                {
                    var a = p!.AsArray();
                    return (a[0]!.GetValue<int>(), S(a[1]), S(a[2]));
                }).ToList();
            switch (S(step["op"]))
            {
                case "tick":
                    tracker.Tick(clock);
                    break;
                case "ticks":
                    for (double x = step["from"]!.GetValue<double>(); x <= step["to"]!.GetValue<double>(); x += step["step"]!.GetValue<double>())
                    {
                        clock = x;
                        tracker.Tick(x);
                    }
                    break;
                case "setting":
                    db.SetSetting(S(step["key"])!, step["value"]?.DeepClone());
                    break;
                case "ignore":
                    db.SetIgnored(db.GameByKey(S(step["key"])!)!.Id, step["value"]!.GetValue<bool>());
                    break;
                case "merge":
                {
                    var a = db.GameByKey(S(step["src"])!)!;
                    var b = db.GameByKey(S(step["dst"])!) ?? db.GetOrCreateGame(S(step["dst"])!, S(step["name"]) ?? "Ziel", "custom");
                    db.MergeGames(a.Id, b.Id);
                    tracker.Rekey(a.Key, b.Key);
                    break;
                }
                case "manual":
                    db.AddManualGame(S(step["exe"])!, S(step["name"])!);
                    tracker.ForceRescan();
                    break;
                case "only_exe":
                    db.SetOnlyExe(db.GameByKey(S(step["key"])!)!.Id, S(step["exe"]));
                    break;
                case "rescan":
                    tracker.ForceRescan();
                    break;
                case "close_all":
                    tracker.CloseAll(clock);
                    break;
                case "close_stale":
                    db.CloseStaleSessions();
                    break;
                default:
                    throw new InvalidOperationException("Unbekannter Schritt: " + step.ToJsonString());
            }
        }
        return 0;
    }

    private static string? S(JsonNode? n) => n?.GetValue<string>();

    private sealed class Source : IProcessSource
    {
        public List<(int, string?, string?)> Procs { get; set; } = [];

        public IEnumerable<(int Pid, string? Name, string? Exe)> Snapshot() => Procs;
    }
}
