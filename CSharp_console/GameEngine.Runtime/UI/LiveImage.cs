using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace GameEngine;

// ==========================================================================
// 読み込みで止まっていても動き続ける絵 (v8.4)。Widget Designer の Palette > Common > LiveImage
//   1 枚の画像 (Image) に、同じ大きさのコマを左上から右へ Columns x Rows で並べておき、Frames コマを Fps でくり返す
//   ふつうの Widget はメインのスレッドが描くので、シーンの切り替えなどでそのスレッドが止まると、絵も止まる。
//   この部品だけは、別のスレッドが、ゲームの窓のすぐ上に重ねた透明な窓 (LiveOverlay) に描く
//   場所 / 大きさ / 不透明度 / 色は、ほかの部品と同じに決まる (止まっている間は、最後に描いたフレームの値)
//   決まり : いつもほかの Widget より手前に出る。回転と切り取り (ClipToBounds) は使わない。ロード画面のような、短い間だけ出す物に使う
// ==========================================================================
public sealed class ULiveImage : UWidget
{
    [AssetPath(AssetKind.Texture)] public string Image = "";
    public int Columns = 1;
    public int Rows = 1;
    /// <summary>使うコマの数 (0 = Columns x Rows)</summary>
    public int Frames;
    public float Fps = 12f;
    public Vector4 ColorAndOpacity = Vector4.One;
    public Vector2 ImageSize = new(64, 64);

    protected override Vector2 ComputeDesiredSize(UIContext context) => ImageSize;

    protected override void OnPaint(UIPainter painter)
    {
        if (string.IsNullOrEmpty(Image) || UI.Manager is not { } manager) return;
        var (columns, rows) = (Math.Max(1, Columns), Math.Max(1, Rows));
        var frames = Math.Clamp(Frames <= 0 ? columns * rows : Frames, 1, columns * rows);
        if (painter.Live is { } live)
        {
            var alpha = Math.Clamp(ColorAndOpacity.W * painter.Opacity, 0, 1);
            if (alpha <= 0.002f) return;
            live.Add(new LiveSprite(manager.Assets.FilePathOf(Image), columns, rows, frames, Math.Max(0, Fps), Bounds, ColorAndOpacity with { W = alpha }));
            return;
        }
        // Widget Designer の中 : 1 コマ目
        var texture = manager.Assets.LoadSpriteTexture(Image);
        if (texture.IsValid) painter.TexturePart(texture.Texture, Vector2.Zero, Size, new Vector2(1f / columns, 1f / rows), ColorAndOpacity);
    }
}

/// <summary>重ねた窓に描く絵 1 つ (Bounds = 窓の中のピクセル。左 / 上 / 右 / 下)</summary>
internal readonly record struct LiveSprite(string File, int Columns, int Rows, int Frames, float Fps, Vector4 Bounds, Vector4 Tint);

/// <summary>
/// ゲームの窓のすぐ上に重ねる透明な窓と、それを描くスレッド。見せる物がある間だけ動く
///   ゲームの窓を持ち主 (owner) にすると、入力の待ち行列がつながり、メインのスレッドと一緒に止まることがある。だから、持ち主にせず、場所と重なりの順を自分で合わせる
/// </summary>
internal sealed class LiveOverlay
{
    private readonly IntPtr _game;
    private readonly object _lock = new();
    private LiveSprite[] _sprites = [];
    private Thread? _thread;
    private long _drawn;

    public LiveOverlay(IntPtr game) => _game = game;

    /// <summary>描いた回数 (確認用。メインのスレッドが止まっていても増える)</summary>
    public long DrawnCount => Interlocked.Read(ref _drawn);
    public bool IsRunning { get { lock (_lock) return _thread != null; } }

    /// <summary>見せる物を渡す (メインのスレッドが、毎フレーム)</summary>
    public void Show(List<LiveSprite> sprites)
    {
        lock (_lock)
        {
            if (!_sprites.AsSpan().SequenceEqual(CollectionsMarshal.AsSpan(sprites))) _sprites = sprites.ToArray();
            if (_sprites.Length == 0 || _thread != null) return;
            _thread = new Thread(run) { IsBackground = true, Name = "Live overlay" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
    }

    private void run()
    {
        var sheets = new Dictionary<string, Bitmap?>();
        var cells = new Dictionary<(LiveSprite Sprite, int Frame), Bitmap>();
        NativeWindow? window = null;
        try
        {
            window = new NativeWindow();
            window.CreateHandle(new CreateParams
            {
                Caption = "", Style = unchecked((int)WS_POPUP), ExStyle = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                X = 0, Y = 0, Width = 1, Height = 1,
            });
            var clock = Stopwatch.StartNew();
            var (shown, last, lastFrames, lastAt) = (false, Array.Empty<LiveSprite>(), Array.Empty<int>(), default(POINT));
            while (true)
            {
                Application.DoEvents();
                LiveSprite[] sprites;
                lock (_lock)
                {
                    sprites = _sprites;
                    if (sprites.Length == 0) { _thread = null; return; }
                }
                var origin = default(POINT);
                if (!IsWindowVisible(_game) || IsIconic(_game) || !ClientToScreen(_game, ref origin))
                {
                    if (shown) ShowWindow(window.Handle, SW_HIDE);
                    shown = false;
                    Thread.Sleep(50);
                    continue;
                }
                var time = clock.Elapsed.TotalSeconds;
                var frames = Array.ConvertAll(sprites, s => (int)((long)(time * s.Fps) % s.Frames));
                if (!shown || sprites != last || !frames.AsSpan().SequenceEqual(lastFrames) || origin.X != lastAt.X || origin.Y != lastAt.Y)
                {
                    if (sprites != last && cells.Count > 256) { foreach (var cell in cells.Values) cell.Dispose(); cells.Clear(); }
                    draw(window.Handle, origin, sprites, frames, sheets, cells);
                    (last, lastFrames, lastAt) = (sprites, frames, origin);
                    Interlocked.Increment(ref _drawn);
                }
                // ゲームの窓のすぐ上に置く (別の窓がゲームより手前なら、その後ろに隠れる)
                var above = GetWindow(_game, GW_HWNDPREV);
                if (above != window.Handle) SetWindowPos(window.Handle, above, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
                if (!shown) ShowWindow(window.Handle, SW_SHOWNOACTIVATE);
                shown = true;
                Thread.Sleep(10);
            }
        }
        catch (Exception ex)
        {
            // 飾りなので、失敗してもゲームは続ける (もう一度は試さない)
            Console.WriteLine($"[UI] Live overlay stopped : {ex.Message}");
        }
        finally
        {
            window?.DestroyHandle();
            foreach (var cell in cells.Values) cell.Dispose();
            foreach (var sheet in sheets.Values) sheet?.Dispose();
        }
    }

    private static void draw(IntPtr window, POINT origin, LiveSprite[] sprites, int[] frames, Dictionary<string, Bitmap?> sheets, Dictionary<(LiveSprite, int), Bitmap> cells)
    {
        var (left, top, right, bottom) = (int.MaxValue, int.MaxValue, int.MinValue, int.MinValue);
        foreach (var s in sprites)
        {
            var b = pixels(s.Bounds);
            (left, top, right, bottom) = (Math.Min(left, b.Left), Math.Min(top, b.Top), Math.Max(right, b.Right), Math.Max(bottom, b.Bottom));
        }
        using var canvas = new Bitmap(Math.Clamp(right - left, 1, 8192), Math.Clamp(bottom - top, 1, 8192), PixelFormat.Format32bppPArgb);
        using (var g = Graphics2D(canvas))
        {
            for (int i = 0; i < sprites.Length; i++)
            {
                var b = pixels(sprites[i].Bounds);
                if (b.Width <= 0 || b.Height <= 0 || cellOf(sprites[i], frames[i], b.Size, sheets, cells) is not { } cell) continue;
                var tint = sprites[i].Tint;
                using var attributes = new ImageAttributes();
                attributes.SetColorMatrix(new ColorMatrix { Matrix00 = tint.X, Matrix11 = tint.Y, Matrix22 = tint.Z, Matrix33 = tint.W });
                g.DrawImage(cell, new Rectangle(b.X - left, b.Y - top, b.Width, b.Height), 0, 0, cell.Width, cell.Height, GraphicsUnit.Pixel, attributes);
            }
        }
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = canvas.GetHbitmap(Color.FromArgb(0));
        var old = SelectObject(memory, bitmap);
        try
        {
            var at = new POINT { X = origin.X + left, Y = origin.Y + top };
            var size = new POINT { X = canvas.Width, Y = canvas.Height };
            var from = default(POINT);
            var blend = new BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(window, screen, ref at, ref size, memory, ref from, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            SelectObject(memory, old);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // 1 コマを、見せる大きさにした物 (色と不透明度は描く時に付ける)
    private static Bitmap? cellOf(LiveSprite s, int frame, Size size, Dictionary<string, Bitmap?> sheets, Dictionary<(LiveSprite, int), Bitmap> cells)
    {
        var key = (s with { Tint = default, Fps = 0, Bounds = new Vector4(size.Width, size.Height, 0, 0) }, frame);
        if (cells.TryGetValue(key, out var made)) return made;
        if (!sheets.TryGetValue(s.File, out var sheet))
        {
            try { using var stream = new MemoryStream(File.ReadAllBytes(s.File)); using var image = new Bitmap(stream); sheet = new Bitmap(image); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Console.WriteLine($"[UI] Live image not loaded : {s.File} ({ex.Message})"); }
            sheets[s.File] = sheet;
        }
        if (sheet == null) return null;
        var (w, h) = (sheet.Width / s.Columns, sheet.Height / s.Rows);
        using var cut = sheet.Clone(new Rectangle(frame % s.Columns * w, frame / s.Columns * h, w, h), PixelFormat.Format32bppPArgb);   // 隣のコマがにじまないように、先に切り出す
        made = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics2D(made))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(cut, new Rectangle(0, 0, size.Width, size.Height));
        }
        return cells[key] = made;
    }

    private static System.Drawing.Graphics Graphics2D(Bitmap bitmap) => System.Drawing.Graphics.FromImage(bitmap);
    private static Rectangle pixels(Vector4 b) =>
        Rectangle.FromLTRB((int)MathF.Round(b.X), (int)MathF.Round(b.Y), (int)MathF.Round(b.Z), (int)MathF.Round(b.W));

    // ---------- Windows ----------
    private const uint WS_POPUP = 0x80000000;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;
    private const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200, GW_HWNDPREV = 3, ULW_ALPHA = 2;
    private const byte AC_SRC_ALPHA = 1;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref POINT point);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, ref POINT at, ref POINT size, IntPtr source, ref POINT from, int key, ref BLENDFUNCTION blend, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
}
