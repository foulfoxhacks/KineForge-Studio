// SPDX-License-Identifier: Apache-2.0
// KineForge Browser (WEB-01..05). Microsoft Edge WebView2 with its sandbox and updates left as Microsoft ships them.
// - Its own profile under the KineForge data folder (never the user's Edge profile); --private uses a
//   throwaway profile that is deleted on exit.
// - No bridge to KineForge or the PC: host objects, web messages, dev tools, autofill and password saving are off.
// - Camera, microphone, location, clipboard read, notifications and downloads: asked every time, default No.
// - Pop-ups open in this window only when the page opened them from a click; others are blocked.
using System.Text.Json;
using KineForge.Common;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace KineForge.Browser;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        CrashLog.Install("browser");
        bool priv = args.Contains("--private");
        string? url = args.SkipWhile(a => a != "--url").Skip(1).FirstOrDefault();
        if (CoreWebView2Environment.GetAvailableBrowserVersionString() is null)
        {
            MessageBox.Show("Microsoft Edge WebView2 Runtime is not installed. Get it from Microsoft (go.microsoft.com/fwlink/p/?LinkId=2124703).", "KineForge Browser");
            return 2;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new BrowserForm(priv, url));
        return 0;
    }
}

internal sealed class BrowserForm : Form
{
    public const string Home = "https://duckduckgo.com/";
    private const string Search = "https://duckduckgo.com/?q=";

    private readonly bool _private;
    private readonly string _profile;
    private readonly string _bookmarksPath = Path.Combine(AppPaths.DataDir, "browser", "bookmarks.json");
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly TextBox _address = new() { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 13f) };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 26, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };
    private readonly Button _back = Btn("◀", "Back"), _fwd = Btn("▶", "Forward"), _reload = Btn("⟳", "Reload"), _home = Btn("⌂", "Home"),
        _zoomOut = Btn("−", "Zoom out"), _zoomIn = Btn("+", "Zoom in"), _star = Btn("☆", "Bookmark this page"), _marks = Btn("☰", "Bookmarks");
    private readonly string? _startUrl;
    private List<Bookmark> _bookmarks = [];

    private sealed record Bookmark(string Title, string Url);

    public BrowserForm(bool priv, string? url)
    {
        _private = priv;
        _startUrl = url;
        _profile = priv ? Path.Combine(Path.GetTempPath(), "KineForge.Browser.Private." + Guid.NewGuid().ToString("N"))
                        : Path.Combine(AppPaths.DataDir, "browser", "profile");
        Text = priv ? "KineForge Browser (private)" : "KineForge Browser";
        Width = 1280; Height = 800;
        BackColor = Color.FromArgb(0x14, 0x18, 0x1F); ForeColor = Color.FromArgb(0xEE, 0xF2, 0xF6);
        _address.BackColor = Color.FromArgb(0x1E, 0x24, 0x2E); _address.ForeColor = ForeColor; _address.BorderStyle = BorderStyle.FixedSingle;

        var bar = new TableLayoutPanel { Dock = DockStyle.Top, Height = 46, ColumnCount = 10, Padding = new Padding(4) };
        foreach (var b in new[] { _back, _fwd, _reload, _home }) { bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48)); }
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
        bar.Controls.AddRange([_back, _fwd, _reload, _home, _address, _zoomOut, _zoomIn, _star, _marks]);
        Controls.Add(_web); Controls.Add(bar); Controls.Add(_status);

        _back.Click += (_, _) => { if (_web.CanGoBack) _web.GoBack(); };
        _fwd.Click += (_, _) => { if (_web.CanGoForward) _web.GoForward(); };
        _reload.Click += (_, _) => _web.Reload();
        _home.Click += (_, _) => Go(Home);
        _zoomIn.Click += (_, _) => _web.ZoomFactor = Math.Min(3, _web.ZoomFactor + 0.1);
        _zoomOut.Click += (_, _) => _web.ZoomFactor = Math.Max(0.5, _web.ZoomFactor - 0.1);
        _star.Click += (_, _) => ToggleBookmark();
        _marks.Click += (_, _) => ShowBookmarks();
        _address.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Go(_address.Text); } };
        Load += async (_, _) => await InitAsync();
        FormClosed += (_, _) => Cleanup();
        LoadBookmarks();
    }

    private static Button Btn(string text, string tip)
    {
        var b = new Button { Text = text, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI Symbol", 13f), AccessibleName = tip };
        b.FlatAppearance.BorderSize = 0;
        new ToolTip().SetToolTip(b, tip);
        return b;
    }

    private async Task InitAsync()
    {
        try
        {
            Directory.CreateDirectory(_profile);
            var env = await CoreWebView2Environment.CreateAsync(null, _profile);
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            _status.Text = "The browser engine could not start: " + e.Message;
            return;
        }
        var core = _web.CoreWebView2;
        var s = core.Settings;
        s.AreHostObjectsAllowed = false;           // WEB-04: no bridge to the app or the PC
        s.IsWebMessageEnabled = false;
        s.AreDevToolsEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = true;
        core.PermissionRequested += OnPermission;
        core.DownloadStarting += OnDownload;
        core.NewWindowRequested += OnNewWindow;
        core.ProcessFailed += (_, e) => BeginInvoke(() =>
            _status.Text = $"The page stopped working ({e.ProcessFailedKind}). Press ⟳ to reload. KineForge tracking is not affected.");
        core.NavigationStarting += (_, e) => { _status.Text = "Loading…"; _address.Text = e.Uri; };
        core.NavigationCompleted += (_, e) =>
        {
            _status.Text = e.IsSuccess ? "" : $"Could not load the page ({e.WebErrorStatus}).";
            UpdateButtons();
        };
        core.SourceChanged += (_, _) => { _address.Text = core.Source; UpdateButtons(); };
        core.DocumentTitleChanged += (_, _) => Text = (core.DocumentTitle is { Length: > 0 } t ? t + " — " : "") + (_private ? "KineForge Browser (private)" : "KineForge Browser");
        Go(_startUrl ?? Home);
    }

    private void UpdateButtons()
    {
        _back.Enabled = _web.CanGoBack; _fwd.Enabled = _web.CanGoForward;
        _star.Text = _bookmarks.Any(b => b.Url == _web.Source?.ToString()) ? "★" : "☆";
    }

    /// <summary>Address or search. Only http and https are opened.</summary>
    internal static string? Resolve(string input)
    {
        input = input.Trim();
        if (input.Length == 0) return null;
        // Anything with a scheme must be http or https (javascript:, file:, data: and the rest are refused).
        if (input.Contains("://") || input.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) || input.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return Uri.TryCreate(input, UriKind.Absolute, out var abs) && abs.Scheme is "http" or "https" ? abs.ToString() : null;
        if (!input.Contains(' ') && (input.Contains('.') || input.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)))
        {
            string scheme = input.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || input.StartsWith("127.") ? "http://" : "https://";
            if (Uri.TryCreate(scheme + input, UriKind.Absolute, out var u)) return u.ToString();
        }
        return Search + Uri.EscapeDataString(input);
    }

    private void Go(string input)
    {
        if (_web.CoreWebView2 is null) return;
        var url = Resolve(input);
        if (url is null) { _status.Text = "Only http and https addresses can be opened."; return; }
        _web.CoreWebView2.Navigate(url);
    }

    private void OnPermission(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        // WEB-03: asked every time for this origin, default No, never remembered in the profile.
        e.SavesInProfile = false;
        var origin = Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : e.Uri;
        var what = e.PermissionKind switch
        {
            CoreWebView2PermissionKind.Microphone => "use your microphone",
            CoreWebView2PermissionKind.Camera => "use your camera",
            CoreWebView2PermissionKind.Geolocation => "know your location",
            CoreWebView2PermissionKind.ClipboardRead => "read your clipboard",
            CoreWebView2PermissionKind.Notifications => "show notifications",
            _ => "use " + e.PermissionKind,
        };
        var r = MessageBox.Show(this, $"{origin} wants to {what}.\n\nAllow it this time?", "KineForge Browser", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        e.State = r == DialogResult.Yes ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        e.Handled = true;
    }

    private void OnDownload(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var name = Path.GetFileName(e.ResultFilePath);
        var r = MessageBox.Show(this, $"Download \"{name}\" ({(e.DownloadOperation.TotalBytesToReceive is { } n ? $"{n / 1048576.0:0.0} MB" : "size unknown")})\nfrom {e.DownloadOperation.Uri}?\n\nIt is saved to {Path.GetDirectoryName(e.ResultFilePath)}.",
            "KineForge Browser", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        e.Cancel = r != DialogResult.Yes;
        e.Handled = true;
        if (!e.Cancel) _status.Text = "Downloading " + name;
    }

    private void OnNewWindow(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;   // no new windows: the panel in VR shows this one
        if (e.IsUserInitiated && Resolve(e.Uri) is { } url) _web.CoreWebView2.Navigate(url);
        else _status.Text = "Blocked a pop-up.";
    }

    // ------------------------------------------------------------------ bookmarks (only stored outside private mode)

    private void LoadBookmarks()
    {
        try { if (File.Exists(_bookmarksPath)) _bookmarks = JsonSerializer.Deserialize<List<Bookmark>>(File.ReadAllText(_bookmarksPath)) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { _bookmarks = []; }
    }

    private void ToggleBookmark()
    {
        var url = _web.Source?.ToString();
        if (url is null || _private) { _status.Text = _private ? "Bookmarks are not saved in a private window." : ""; return; }
        var existing = _bookmarks.FirstOrDefault(b => b.Url == url);
        if (existing is not null) _bookmarks.Remove(existing);
        else _bookmarks.Add(new Bookmark(_web.CoreWebView2?.DocumentTitle is { Length: > 0 } t ? t : url, url));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_bookmarksPath)!);
            File.WriteAllText(_bookmarksPath, JsonSerializer.Serialize(_bookmarks, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _status.Text = "Could not save bookmarks: " + e.Message; }
        UpdateButtons();
    }

    private void ShowBookmarks()
    {
        var menu = new ContextMenuStrip { Font = new Font("Segoe UI", 12f) };
        if (_bookmarks.Count == 0) menu.Items.Add(new ToolStripMenuItem("No bookmarks yet (☆ adds this page)") { Enabled = false });
        foreach (var b in _bookmarks) menu.Items.Add(b.Title, null, (_, _) => Go(b.Url));
        menu.Show(_marks, new Point(0, _marks.Height));
    }

    private void Cleanup()
    {
        _web.Dispose();
        if (!_private) return;
        // The private profile is deleted after the browser processes have exited.
        for (int i = 0; i < 20 && Directory.Exists(_profile); i++)
        {
            try { Directory.Delete(_profile, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
    }
}
