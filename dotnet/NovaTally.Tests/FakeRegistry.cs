using NovaTally.Core.Library;

namespace NovaTally.Tests;

/// <summary>Registry aus Testdaten: Pfad (mit <c>\</c>, ohne Zweig) → Werte; Unterschlüssel ergeben sich aus den Pfaden.</summary>
public sealed class FakeRegistry : IRegistry
{
    private readonly Dictionary<string, Dictionary<string, object?>> _keys = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Schlüssel mit Werten anlegen, z. B. <c>Add("HKEY_CURRENT_USER", @"Software\Valve\Steam", ("SteamPath", "C:/Steam"))</c>.</summary>
    public FakeRegistry Add(string root, string path, params (string Name, object? Value)[] values)
    {
        var full = root + "\\" + path;
        if (!_keys.TryGetValue(full, out var dict))
            _keys[full] = dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (n, v) in values)
            dict[n] = v;
        // übergeordnete Schlüssel existieren auch
        var parts = full.Split('\\');
        for (int i = 2; i < parts.Length; i++)
        {
            var parent = string.Join('\\', parts[..i]);
            if (!_keys.ContainsKey(parent))
                _keys[parent] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        }
        return this;
    }

    /// <summary>Schreiben schlägt fehl (z. B. keine Rechte).</summary>
    public bool ReadOnly { get; set; }

    public void SetString(string root, string path, string name, string value)
    {
        if (ReadOnly)
            throw new UnauthorizedAccessException("nur lesbar");
        Add(root, path, (name, value));
    }

    public bool DeleteValue(string root, string path, string name)
    {
        if (ReadOnly)
            return false;
        return _keys.TryGetValue(root + "\\" + path, out var dict) && dict.Remove(name);
    }

    /// <summary>Wert lesen (null: Schlüssel oder Wert fehlt).</summary>
    public object? Value(string root, string path, string name) =>
        _keys.TryGetValue(root + "\\" + path, out var dict) ? dict.GetValueOrDefault(name) : null;

    public IRegistryKey? Open(string root, string path, RegView view = RegView.Default)
    {
        var full = root + "\\" + path;
        return _keys.ContainsKey(full) ? new Key(this, full) : null;
    }

    private sealed class Key(FakeRegistry reg, string path) : IRegistryKey
    {
        public object? GetValue(string name) => reg._keys[path].GetValueOrDefault(name);

        public IEnumerable<string> SubKeyNames() =>
            reg._keys.Keys.Where(k => k.Length > path.Length + 1 && k.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)
                                      && k.IndexOf('\\', path.Length + 1) < 0)
                .Select(k => k[(path.Length + 1)..]).ToList();

        public IRegistryKey? OpenSubKey(string name)
        {
            var full = path + "\\" + name;
            return reg._keys.ContainsKey(full) ? new Key(reg, full) : null;
        }

        public void Dispose()
        {
        }
    }
}
