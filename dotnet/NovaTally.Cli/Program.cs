// NovaTally.Cli – Server und Oberfläche ohne Windows-Teil (Tray, Fenster, Tracker), z. B. unter Linux zum Entwickeln
// und für tools/ui_check.py:
//
//   NovaTally.Cli serve [--demo] [--headless] [--port N] [--token SCHLÜSSEL]
if (args.Length >= 1 && args[0] == "serve")
    return NovaTally.Cli.ServeCommand.Run(args[1..]);
Console.Error.WriteLine("Aufruf: NovaTally.Cli serve [--demo] [--headless] [--port N] [--token SCHLÜSSEL]");
return 2;
