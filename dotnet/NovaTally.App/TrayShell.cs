using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using NovaTally.Core;
using NovaTally.Core.Desktop;
using NovaTally.Server;

namespace NovaTally.App;

/// <summary>Tray-Symbol und Fenster (wie <c>tray.Tray</c> + <c>window.AppWindow</c>), alles im UI-Thread. Aufrufe
/// aus anderen Threads (Server, Tracker) gehen über <see cref="Control.BeginInvoke(Delegate)"/>.
/// Ohne WebView2-Laufzeit öffnet „NovaTally öffnen“ die Oberfläche im Browser (wie der Ausweichweg in 1.x).</summary>
internal sealed partial class TrayShell : IAppShell
{
    private readonly ShellContext _c;
    private readonly TrayModel _model;
    private readonly Control _ui = new();
    private readonly NotifyIcon _icon = new();
    private readonly ToolStripMenuItem _pauseItem;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = TrayText.UpdateSeconds * 1000 };
    private MainWindow? _window;
    private bool _useBrowser;
    private bool? _iconPaused;
    private bool _closing;

    public TrayShell(ShellContext c)
    {
        _c = c;
        _model = new TrayModel(c.Ctx.Db, c.Ctx.Now, c.Ctx.Tz);
        _ui.CreateControl();
        _ = _ui.Handle;  // Fenster-Handle jetzt anlegen, damit BeginInvoke aus anderen Threads sofort geht
        try
        {
            c.Log.Info("WebView2 " + CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch (Exception e)  // WebView2RuntimeNotFoundException u. a.
        {
            _useBrowser = true;
            c.Log.Warning("WebView2 fehlt – die Oberfläche öffnet im Browser (" + e.GetType().Name + ")");
        }

        var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("NovaTally öffnen", null, (_, _) => ShowOnUi());
        open.Font = new Font(open.Font, FontStyle.Bold);
        _pauseItem = new ToolStripMenuItem("Tracking pausieren", null, (_, _) => TogglePause());
        menu.Items.AddRange([open, _pauseItem, new ToolStripSeparator(), new ToolStripMenuItem("Beenden", null, (_, _) => c.RequestQuit())]);
        menu.Opening += (_, _) => _pauseItem.Checked = _model.Paused;
        _icon.ContextMenuStrip = menu;
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ShowOnUi();
        };
        _timer.Tick += (_, _) => TickTray();
        UpdateIcon();
    }

    public void Run(bool showAtStart, CancellationToken stop)
    {
        SystemEvents.SessionEnding += OnSessionEnding;
        using var reg = stop.Register(() => Post(ExitLoop));
        _icon.Visible = true;
        _timer.Start();
        if (showAtStart)
            ShowOnUi();
        if (!stop.IsCancellationRequested)
            Application.Run();
        SystemEvents.SessionEnding -= OnSessionEnding;
        _timer.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _window?.Dispose();
    }

    public void ShowWindow() => Post(ShowOnUi);

    public void Refresh() => Post(UpdateIcon);

    private void Post(Action action)
    {
        try
        {
            if (!_ui.IsDisposed)
                _ui.BeginInvoke(action);
        }
        catch (InvalidOperationException)  // UI schon beendet
        {
        }
    }

    // Windows meldet sich ab bzw. fährt herunter: sauber beenden (Sitzungen schließen), nie blockieren
    private void OnSessionEnding(object? sender, SessionEndingEventArgs e) => _c.RequestQuit();

    private void ExitLoop()
    {
        _closing = true;
        _timer.Stop();
        _window?.Quit();
        Application.ExitThread();
    }

    private void ShowOnUi()
    {
        if (_closing)
            return;
        if (_useBrowser)
        {
            _c.Platform.OpenInBrowser(_c.EntryUrl, _c.Ctx.PageAuthorized);
            return;
        }
        if (_window is null || _window.IsDisposed)
        {
            _window = new MainWindow(_c.Url, _c.EntryUrl, Path.Combine(_c.DataDir, "webview"), FirstHideHint, _c.RequestQuit, WebViewFailed, _c.Log.Info);
        }
        _window.ShowAndActivate();
    }

    private void WebViewFailed(Exception e)
    {
        _c.Log.Log("Eigenes Fenster konnte nicht starten – nutze Edge/Browser", e);
        _useBrowser = true;
        var w = _window;
        _window = null;
        w?.Quit();
        w?.Dispose();
        if (!_closing)
            _c.Platform.OpenInBrowser(_c.EntryUrl, _c.Ctx.PageAuthorized);
    }

    private void FirstHideHint()
    {
        if (_model.FirstHideHint() is { } text)
            Notify(text);
    }

    private void TogglePause()
    {
        _model.TogglePause();
        UpdateIcon();
    }

    private void TickTray()
    {
        try
        {
            var (title, notes) = _model.Tick();
            if (_icon.Text != title)
                _icon.Text = title;
            foreach (var n in notes)
                Notify(n);
            if (_iconPaused != _model.Paused)
                UpdateIcon();
        }
        catch (Exception e)  // der Tooltip darf das Tray-Symbol nie lahmlegen
        {
            _c.Log.Log("Tray-Aktualisierung fehlgeschlagen", e);
        }
    }

    private void UpdateIcon()
    {
        try
        {
            bool paused = _model.Paused;
            if (_iconPaused != paused)
            {
                var old = _icon.Icon;
                _icon.Icon = MakeIcon(paused, Math.Max(16, SystemInformation.SmallIconSize.Width));
                old?.Dispose();
                _iconPaused = paused;
            }
            _icon.Text = _model.Title();
            _pauseItem.Checked = paused;
        }
        catch (Exception e)
        {
            _c.Log.Log("Tray-Symbol konnte nicht aktualisiert werden", e);
        }
    }

    private void Notify(string text)
    {
        try
        {
            _icon.ShowBalloonTip(10_000, Config.AppName, text, ToolTipIcon.None);
        }
        catch (Exception)  // nicht jedes System kann das
        {
            _c.Log.Info("Hinweis: " + text);
        }
    }

    /// <summary>Symbol aus <see cref="TrayIconArt"/> (RGBA) als Windows-Icon.</summary>
    internal static Icon MakeIcon(bool paused, int size)
    {
        var rgba = TrayIconArt.Draw(paused, size);
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bgra = new byte[rgba.Length];
            for (int i = 0; i < rgba.Length; i += 4)
            {
                bgra[i] = rgba[i + 2];
                bgra[i + 1] = rgba[i + 1];
                bgra[i + 2] = rgba[i];
                bgra[i + 3] = rgba[i + 3];
            }
            for (int y = 0; y < size; y++)
                Marshal.Copy(bgra, y * size * 4, data.Scan0 + y * data.Stride, size * 4);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        var h = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(h);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(h);
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr hIcon);
}
