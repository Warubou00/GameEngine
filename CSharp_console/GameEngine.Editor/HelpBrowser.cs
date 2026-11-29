using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace GameEngine.Editor;

// ==========================================================================
// ヘルプの窓 (v3.0。Help > Editor Manual / Developer Reference、インスペクターのコンポーネントの右クリック > Open Manual)
//   エディターと一緒に出す HTML (exe の横の Docs) を WebView2 (Edge) で開く
//     Docs/Manual/index.html    : エディターの使い方 / 毎フレームの流れ / 組み込みのコンポーネント (Docs/Manual/make_manual.py が作る)
//     Docs/Reference/index.html : エンジンの開発者向けのリファレンス (Docs/Reference/make_reference.py が作る)
//   ImGui の窓ではなく別の窓 (WinForms)。エディターの画面の子にすると、ImGui のメニュー / ポップアップがその下に隠れるため
//   窓は自分のスレッド (STA + Application.Run) で動かす。エンジンのメッセージのループに頼らない (WebView2 は多くのメッセージを使う)
//   WebView2 Runtime が無い PC (古い Windows 10 など) では、いつものブラウザで開く
//   WebView2 のデータ (キャッシュなど) は %LOCALAPPDATA%\<エンジン名>\Editor\WebView2 (Package のフォルダに書かない)
// ==========================================================================
internal sealed class HelpBrowser : IDisposable
{
    public const string ManualPage = "Manual";
    public const string ReferencePage = "Reference";

    private Thread? _thread;
    private HelpForm? _form;
    private readonly object _lock = new();

    /// <summary>HTML を置いたフォルダ (exe の横の Docs)</summary>
    public static string DocsFolder => Path.Combine(AppContext.BaseDirectory, "Docs");
    public static string PagePath(string page) => Path.Combine(DocsFolder, page, "index.html");

    /// <summary>ページの URL (file:///.../index.html#anchor)</summary>
    public static string PageUrl(string page, string? anchor = null) =>
        new Uri(PagePath(page)).AbsoluteUri + (string.IsNullOrEmpty(anchor) ? "" : "#" + Uri.EscapeDataString(anchor).Replace("%2F", "/"));

    /// <summary>窓が開いているか</summary>
    public bool IsOpen { get { lock (_lock) return _form is { IsDisposed: false }; } }
    /// <summary>WebView2 で表示できたか (false : まだ / 使えずにブラウザで開いた)</summary>
    public bool IsReady => _form?.Ready ?? false;
    /// <summary>今表示している URL (確認用)</summary>
    public string? CurrentUrl => _form?.CurrentUrl;
    /// <summary>最後に WebView2 が使えなかった理由 (使えた時は null)</summary>
    public string? LastError { get; private set; }
    /// <summary>テスト : ブラウザで開くのを止める (WebView2 が無い時に、ブラウザの窓を出さない)</summary>
    public bool SuppressExternalBrowser { get; set; }
    /// <summary>テスト : 窓を出しても前に出さない (確認の間に、使っている人の操作を奪わない)</summary>
    public bool SuppressActivation { get; set; }
    /// <summary>ページの読み込みが終わった回数 (確認用)</summary>
    public int NavigationCount => _form?.NavigationCount ?? 0;

    /// <summary>確認用 : 今のページで JavaScript を動かし、結果 (JSON) を返す。窓が無い / まだなら null</summary>
    public Task<string?> RunScriptForTest(string script)
    {
        var form = _form;
        if (form is not { IsDisposed: false } || !form.Ready) return Task.FromResult<string?>(null);
        var done = new TaskCompletionSource<string?>();
        try
        {
            form.BeginInvoke(async () =>
            {
                try { done.TrySetResult(await form.ExecuteScript(script)); }
                catch (Exception ex) { done.TrySetResult("error: " + ex.Message); }
            });
        }
        catch (InvalidOperationException) { done.TrySetResult(null); }
        return done.Task;
    }

    /// <summary>ページを開く (窓が無ければ作る。あればそのページへ移って前に出す)</summary>
    public void Open(string page, string? anchor = null)
    {
        var path = PagePath(page);
        if (!File.Exists(path))
        {
            LastError = $"Help page not found: {path}";
            Console.WriteLine($"[Help] {LastError}");
            return;
        }
        var url = PageUrl(page, anchor);
        lock (_lock)
        {
            if (_form is { IsDisposed: false } form)
            {
                form.BeginInvoke(() => form.NavigateTo(url));
                return;
            }
            var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                Application.EnableVisualStyles();
                var f = new HelpForm(this, url);
                lock (_lock) _form = f;
                ready.Set();
                Application.Run(f);
                lock (_lock) { if (_form == f) _form = null; }
            }) { IsBackground = true, Name = "Help Browser" };   // エディターを閉じたら一緒に終わる
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait(5000);
        }
    }

    /// <summary>窓を閉じる</summary>
    public void Close()
    {
        HelpForm? form;
        lock (_lock) form = _form;
        if (form is { IsDisposed: false })
        {
            try { form.BeginInvoke(() => form.Close()); } catch (InvalidOperationException) { }   // 閉じている途中
        }
    }

    public void Dispose()
    {
        Close();
        _thread?.Join(2000);
    }

    // WebView2 が使えない時 : いつものブラウザで開く
    internal void FallbackToBrowser(string url, string reason)
    {
        LastError = reason;
        Console.WriteLine($"[Help] WebView2 is not available ({reason}). Opening in the default browser.");
        if (SuppressExternalBrowser) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Console.WriteLine($"[Help] Could not open {url} ({ex.Message})"); }
    }

    // ---------------------------------------------------------------------
    // 窓 (ツールバー : 戻る / 進む / Manual / Developer Reference / ブラウザで開く + WebView2)
    // ---------------------------------------------------------------------
    private sealed class HelpForm : Form
    {
        private readonly HelpBrowser _owner;
        private readonly WebView2 _view = new() { Dock = DockStyle.Fill };
        private readonly ToolStripButton _back, _forward;
        private string _pending;
        public volatile bool Ready;
        public volatile string? CurrentUrl;
        public volatile int NavigationCount;

        // 確認の時は前に出さない (SuppressActivation)
        protected override bool ShowWithoutActivation => _owner.SuppressActivation;
        public Task<string> ExecuteScript(string script) => _view.CoreWebView2.ExecuteScriptAsync(script);

        public HelpForm(HelpBrowser owner, string url)
        {
            _owner = owner;
            _pending = url;
            Text = $"{EngineInfo.Name} Help";
            Size = new Size(1280, 860);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath); } catch { }   // エディターのアイコン

            var bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top };
            _back = new ToolStripButton("◀ Back", null, (_, _) => { if (_view.CanGoBack) _view.GoBack(); }) { Enabled = false };
            _forward = new ToolStripButton("Forward ▶", null, (_, _) => { if (_view.CanGoForward) _view.GoForward(); }) { Enabled = false };
            bar.Items.Add(_back);
            bar.Items.Add(_forward);
            bar.Items.Add(new ToolStripSeparator());
            bar.Items.Add(new ToolStripButton("Editor Manual", null, (_, _) => NavigateTo(PageUrl(ManualPage))));
            bar.Items.Add(new ToolStripButton("Developer Reference", null, (_, _) => NavigateTo(PageUrl(ReferencePage))));
            bar.Items.Add(new ToolStripSeparator());
            bar.Items.Add(new ToolStripButton("Open in Browser", null, (_, _) =>
            {
                var u = CurrentUrl ?? _pending;
                try { Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); } catch { }
            }));
            Controls.Add(_view);
            Controls.Add(bar);
            Load += async (_, _) => await initAsync();
        }

        private async Task initAsync()
        {
            try
            {
                var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), EngineInfo.Name, "Editor", "WebView2");
                var env = await CoreWebView2Environment.CreateAsync(null, data);
                await _view.EnsureCoreWebView2Async(env);
                var core = _view.CoreWebView2;
                core.Settings.AreDevToolsEnabled = true;
                core.Settings.IsStatusBarEnabled = true;
                core.HistoryChanged += (_, _) => { _back.Enabled = _view.CanGoBack; _forward.Enabled = _view.CanGoForward; };
                core.SourceChanged += (_, _) => CurrentUrl = core.Source;
                core.NavigationCompleted += (_, _) => NavigationCount++;
                core.DOMContentLoaded += (_, _) => CurrentUrl = core.Source;   // 同じページの # だけ変えた時は SourceChanged だけ
                // ページの外 (http / https のリンク) はいつものブラウザで開く (ヘルプの窓はエディターの Docs だけを見る)
                core.NewWindowRequested += (_, e) => { e.Handled = true; openOutside(e.Uri); };
                core.NavigationStarting += (_, e) =>
                {
                    if (!e.Uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && !e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
                    { e.Cancel = true; openOutside(e.Uri); }
                };
                Ready = true;
                core.Navigate(_pending);
            }
            catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or FileNotFoundException or DllNotFoundException)
            {
                _owner.FallbackToBrowser(_pending, ex.Message);
                Close();
            }
        }

        private static void openOutside(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
        }

        public void NavigateTo(string url)
        {
            _pending = url;
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (!_owner.SuppressActivation) Activate();
            if (Ready) _view.CoreWebView2.Navigate(url);   // まだなら initAsync が開く
        }
    }
}
