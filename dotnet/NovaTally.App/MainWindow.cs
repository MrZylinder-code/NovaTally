using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using NovaTally.Core;
using NovaTally.Core.Desktop;

namespace NovaTally.App;

/// <summary>Das eine NovaTally-Fenster mit WebView2 (wie <c>window.AppWindow</c>). Schließen (X) versteckt es nur;
/// beim Herunterfahren schließt es sofort und beendet NovaTally – es blockiert das Herunterfahren nie. WebView2 wird
/// erst beim ersten Zeigen geladen (spart Speicher beim Autostart ohne Fenster) und wieder freigegeben, wenn das
/// Fenster eine Weile versteckt ist (<see cref="WebViewRelease"/>).</summary>
internal sealed class MainWindow : Form
{
    private const int Width0 = 1320, Height0 = 880;

    private WebView2 _web;
    private readonly System.Windows.Forms.Timer _releaseTimer = new();
    private readonly WindowCloseLogic _close = new();
    private readonly string _url;
    private readonly string _entryUrl;
    private readonly string _userData;
    private readonly Action _onFirstHide;
    private readonly Action _onShutdown;
    private readonly Action<Exception> _onFailed;
    private readonly Action<string> _log;
    private bool _initStarted;
    private bool _loggedLoad;
    private Task? _init;
    private string? _resumeUrl;

    /// <param name="url">Adresse der Oberfläche: Was darunter liegt, bleibt im Fenster.</param>
    /// <param name="entryUrl">Adresse zum Öffnen, mit dem Zugriffsschlüssel dieser Instanz.</param>
    public MainWindow(string url, string entryUrl, string userData, Action onFirstHide, Action onShutdown, Action<Exception> onFailed, Action<string> log)
    {
        _log = log;
        _url = url;
        _entryUrl = entryUrl;
        _userData = userData;
        _onFirstHide = onFirstHide;
        _onShutdown = onShutdown;
        _onFailed = onFailed;
        Text = Config.AppName;
        BackColor = ColorTranslator.FromHtml("#0f1013");  // wie die Oberfläche: nichts blitzt weiß auf
        _web = NewWebView();
        _releaseTimer.Interval = (int)WebViewRelease.Delay(Environment.GetEnvironmentVariable(WebViewRelease.DelayVariable)).TotalMilliseconds;
        _releaseTimer.Tick += (_, _) => ReleaseWebView();
        StartPosition = FormStartPosition.CenterScreen;
        try
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch (Exception e) when (e is ArgumentException or IOException)
        {
        }
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, Width0, Height0);
        var size = LogicalToDeviceUnits(new Size(Width0, Height0));
        Size = new Size(Math.Min(size.Width, area.Width), Math.Min(size.Height, area.Height));
        MinimumSize = LogicalToDeviceUnits(new Size(960, 640));
        Controls.Add(_web);
    }

    /// <summary>Fenster zeigen und nach vorn holen.</summary>
    public void ShowAndActivate()
    {
        _releaseTimer.Stop();
        if (!_initStarted)
        {
            _initStarted = true;
            _init = InitAsync();
        }
        Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    /// <summary>Wirklich schließen (Tray → Beenden, Neustart nach Update).</summary>
    public void Quit()
    {
        _close.Quit();
        Close();
    }

    private WebView2 NewWebView() => new() { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };

    /// <summary>WebView2 freigeben, solange das Fenster versteckt ist: Die Edge-Prozesse beenden sich, das Fenster
    /// selbst (Größe, Position) bleibt. Das nächste Zeigen lädt die zuletzt offene Seite neu.</summary>
    private void ReleaseWebView()
    {
        _releaseTimer.Stop();
        if (Visible || IsDisposed || !_initStarted || _close.Quitting)
            return;
        if (_init is { IsCompleted: false })
        {
            _releaseTimer.Start();  // lädt noch – später erneut versuchen
            return;
        }
        try
        {
            _resumeUrl = _web.CoreWebView2?.Source;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
        }
        var old = _web;
        _web = NewWebView();
        Controls.Remove(old);
        old.Dispose();
        Controls.Add(_web);
        _initStarted = false;
        _loggedLoad = false;
        _init = null;
        _log("Fenster: WebView2 freigegeben (Fenster seit " + FormatDelay() + " versteckt)");
    }

    private string FormatDelay()
    {
        var t = TimeSpan.FromMilliseconds(_releaseTimer.Interval);
        return t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0} min" : $"{t.TotalSeconds:0} s";
    }

    private async Task InitAsync()
    {
        try
        {
            var web = _web;
            var env = await CoreWebView2Environment.CreateAsync(null, _userData);
            await web.EnsureCoreWebView2Async(env);
            var core = web.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = true;
            // Links nach außen (z. B. Releases) im Browser öffnen, nie ein zweites WebView-Fenster
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenExternal(e.Uri);
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith(_url, StringComparison.OrdinalIgnoreCase) && !e.Uri.StartsWith("blob:", StringComparison.Ordinal)
                    && !e.Uri.StartsWith("data:", StringComparison.Ordinal))
                {
                    e.Cancel = true;
                    OpenExternal(e.Uri);
                }
            };
            core.DocumentTitleChanged += (_, _) => Text = Config.AppName;  // Fenstertitel bleibt „NovaTally“
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess)
                    _log($"Fenster: Oberfläche nicht geladen ({e.WebErrorStatus})");
                else if (!_loggedLoad)
                {
                    _loggedLoad = true;
                    _log("Fenster: Oberfläche geladen (WebView2 " + env.BrowserVersionString + ")");
                }
            };
            web.Source = new Uri(WebViewRelease.ResumeUrl(_resumeUrl, _url, _entryUrl));
        }
        catch (Exception e)  // z. B. WebView2-Laufzeit fehlt oder lässt sich nicht starten
        {
            _onFailed(e);
        }
    }

    private static void OpenExternal(string uri)
    {
        if (!uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        bool shuttingDown = e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing
                            || WindowsPlatform.ShuttingDown();
        switch (_close.OnClosing(shuttingDown))
        {
            case WindowCloseAction.Hide:
                e.Cancel = true;
                Hide();
                _releaseTimer.Start();
                if (_close.FirstHide)
                    _onFirstHide();
                break;
            case WindowCloseAction.CloseForShutdown:
                _onShutdown();  // NIE abbrechen – sonst „NovaTally verhindert das Herunterfahren“
                break;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _releaseTimer.Dispose();
        base.Dispose(disposing);
    }
}
