using System.Runtime.Versioning;
using Microsoft.Win32;

namespace NovaTally.Core.Library;

/// <summary>Ansicht der Registry wie <c>KEY_WOW64_64KEY</c>/<c>KEY_WOW64_32KEY</c> (Default: die des Prozesses).</summary>
public enum RegView
{
    Default,
    Registry64,
    Registry32,
}

/// <summary>Lesender Zugriff auf die Windows-Registry – unter Linux und in Tests durch Testdaten ersetzbar.</summary>
public interface IRegistry
{
    /// <summary>Schlüssel öffnen; <c>root</c> ist <c>HKEY_CURRENT_USER</c> oder <c>HKEY_LOCAL_MACHINE</c>. Null, wenn er fehlt.</summary>
    IRegistryKey? Open(string root, string path, RegView view = RegView.Default);
}

public interface IRegistryKey : IDisposable
{
    object? GetValue(string name);

    IEnumerable<string> SubKeyNames();

    IRegistryKey? OpenSubKey(string name);
}

/// <summary>Die echte Registry (nur Windows).</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRegistry : IRegistry
{
    public IRegistryKey? Open(string root, string path, RegView view = RegView.Default)
    {
        var hive = root switch
        {
            "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            _ => throw new ArgumentException("Unbekannter Registry-Zweig: " + root),
        };
        var rv = view switch
        {
            RegView.Registry64 => RegistryView.Registry64,
            RegView.Registry32 => RegistryView.Registry32,
            _ => RegistryView.Default,
        };
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, rv);
            var key = baseKey.OpenSubKey(path, writable: false);
            return key is null ? null : new Key(key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private sealed class Key(RegistryKey key) : IRegistryKey
    {
        public object? GetValue(string name)
        {
            try
            {
                return key.GetValue(name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return null;
            }
        }

        public IEnumerable<string> SubKeyNames()
        {
            try
            {
                return key.GetSubKeyNames();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return [];
            }
        }

        public IRegistryKey? OpenSubKey(string name)
        {
            try
            {
                var sub = key.OpenSubKey(name, writable: false);
                return sub is null ? null : new Key(sub);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return null;
            }
        }

        public void Dispose() => key.Dispose();
    }
}
