using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using GameEngine.Rendering;

namespace GameEngine.Editor;

// ==========================================================================
// v8.3.1 : Forward + SSAO で、自分のシェーダーの物の後ろにある普通の物が透けない (--editor-test-section customshader-ambient)
//   環境光は別の描画先に描き、最後に「環境光 × 遮蔽」を足す。自分のシェーダーが環境光の描画先に触らないと、
//   隠した物の環境光が残り、手前の物の上に足されて透けて見える
//   見分け方 : 遮蔽の強さを 0 にした SSAO の絵は、SSAO を切った絵と同じはず。窓を撮って画素で比べる
//   環境変数 CUSTOM_AMBIENT_SAVE=フォルダ : 撮った絵を PNG で残す
//   撮る (--editor-test-section customshader-ambient-view) : CUSTOM_AMBIENT_SCENE のシーン (Assets/...) を、
//     CUSTOM_AMBIENT_VIEW="x y z 左右の角度 上下の角度" から SSAO 無し / 有りで撮る (シーンは保存しない)
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string AmbientTestFolder = "Assets/_CustomAmbientTest";

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr deviceContext, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rectangle rect);   // Rectangle の幅 / 高さの所に右 / 下が入る

    // エディターの窓 (後ろにあっても撮れる)。戻り値 = BGRA
    private static (byte[] Pixels, int Width, int Height) captureEditorWindow(string? saveAs)
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var window = process.MainWindowHandle;
        if (window == IntPtr.Zero || !GetWindowRect(window, out var r)) return (Array.Empty<byte>(), 0, 0);
        int width = r.Width - r.X, height = r.Height - r.Y;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
        {
            var dc = g.GetHdc();
            PrintWindow(window, dc, 2);   // PW_RENDERFULLCONTENT : DirectX の絵も入る
            g.ReleaseHdc(dc);
        }
        if (saveAs != null) bitmap.Save(saveAs, ImageFormat.Png);
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width * 4, width * 4);
        bitmap.UnlockBits(data);
        return (pixels, width, height);
    }

    private IEnumerable<int> customShaderAmbientView()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        var save = Environment.GetEnvironmentVariable("CUSTOM_AMBIENT_SAVE") ?? ".";
        var view = (Environment.GetEnvironmentVariable("CUSTOM_AMBIENT_VIEW") ?? "0 2 -5 0 10").Split(' ').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        _app.OpenScene(_app.Database.FullPath(Environment.GetEnvironmentVariable("CUSTOM_AMBIENT_SCENE") ?? "Assets/Scenes/toon_stage.scene.json"));
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        _app.Selected = Entity.Null;
        _app.SetEditorCamera(new Vector3(view[0], view[1], view[2]), view[3], view[4]);
        foreach (var ssao in new[] { false, true })
        {
            foreach (var e in World.Entities.Where(e => World.Has<Camera>(e)).ToList()) World.Get<Camera>(e).Ssao.Enabled = ssao;
            for (int i = 0; i < 40; i++) yield return 0;
            captureEditorWindow(Path.Combine(save, $"view_{(ssao ? "ssao" : "off")}.png"));
        }
    }

    private IEnumerable<int> customShaderAmbient()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        var assets = _app.Engine.Assets;
        var database = _app.Database;
        var save = Environment.GetEnvironmentVariable("CUSTOM_AMBIENT_SAVE");
        Directory.CreateDirectory(database.FullPath(AmbientTestFolder));

        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        // 奥に明るい普通の箱、手前に自分のシェーダーの板 (左から 不透明 / 輪郭線 / アルファ / 加算 / 乗算済み)
        var white = assets.CreateMaterialAsset(AmbientTestFolder, "White");
        white.Roughness = 1.0f;
        white.Apply();
        toonPrimitive(PrimitiveShape.Cube, white, new Vector3(0, 1.5f, 3.0f), new Vector3(9.0f, 4.0f, 0.5f), "Behind");
        var headers = new[]
        {
            ("Opaque",        "", "0.02f, 0.03f, 0.05f, 1.0f"),
            ("Outline",       "// @outline on\n// @outline-width W\n// @param float W 24\n", "0.05f, 0.02f, 0.02f, 1.0f"),
            ("Alpha",         "// @queue transparent\n// @blend alpha\n", "0.02f, 0.03f, 0.05f, 0.75f"),
            ("Additive",      "// @queue transparent\n// @blend additive\n", "0.05f, 0.0f, 0.0f, 1.0f"),
            ("Premultiplied", "// @queue transparent\n// @blend premultiplied\n", "0.02f, 0.03f, 0.05f, 0.75f"),
        };
        var valid = true;
        for (int i = 0; i < headers.Length; i++)
        {
            var (name, header, color) = headers[i];
            var path = $"{AmbientTestFolder}/{name}.hlsl";
            File.WriteAllText(database.FullPath(path), $"{header}float4 Surface(SurfaceInput IN) {{ return float4({color}); }}");
            database.Refresh();
            var material = assets.CreateMaterialAsset(AmbientTestFolder, name);
            material.Shader = path;
            material.Apply();
            var shader = assets.LoadShader(path);
            if (!shader.IsValid) { valid = false; Console.WriteLine($"[Test] {name} : {shader.Error}"); }
            toonPrimitive(PrimitiveShape.Cube, material, new Vector3((i - 2) * 1.5f, 1.5f, 0), new Vector3(0.9f, 1.6f, 0.2f), name);
        }
        _app.Selected = Entity.Null;
        _app.SetEditorCamera(new Vector3(0, 1.5f, -6.0f), 0.0f, 0.0f);
        check(valid, "[custom-ambient] the test shaders compile");

        foreach (var (label, aa) in new[] { ("no AA", AntiAliasing.None), ("MSAA 4x", AntiAliasing.Msaa4x) })
        {
            var shots = new List<(byte[] Pixels, int Width, int Height)>();
            foreach (var ssao in new[] { false, true })
            {
                toonCameraAndSun(RenderPath.Forward, aa, ssao, Tonemapper.None, 30.0f, 45.0f);
                foreach (var e in World.Entities.Where(e => World.Has<Camera>(e)).ToList()) World.Get<Camera>(e).Ssao.Intensity = 0.0f;
                for (int i = 0; i < 12; i++) yield return 0;
                shots.Add(captureEditorWindow(save == null ? null : Path.Combine(save, $"ambient_{aa}_{(ssao ? "ssao" : "off")}.png")));
            }
            var (a, width, height) = shots[0];
            var b = shots[1].Pixels;
            // 窓の真ん中 (シーンビューの中) だけ比べる
            int different = 0, total = 0, worst = 0, dark = 0;
            if (a.Length > 0 && a.Length == b.Length)
                for (int y = height / 5; y < height * 3 / 5; y++)
                    for (int x = width / 4; x < width * 3 / 4; x++)
                    {
                        var at = (y * width + x) * 4;
                        var d = 0;
                        for (int c = 0; c < 3; c++) d = Math.Max(d, Math.Abs(a[at + c] - b[at + c]));
                        worst = Math.Max(worst, d);
                        if (d > 6) different++;
                        if (Math.Max(a[at], Math.Max(a[at + 1], a[at + 2])) is > 20 and < 100) dark++;   // 板 (暗い色) が写っている
                        total++;
                    }
            check(total > 0 && dark > total / 50, $"[custom-ambient] {label} : the window is captured with the test objects ({width}x{height}, {dark} dark of {total})");
            check(total > 0 && different < total / 2000, $"[custom-ambient] {label} : objects behind custom shaders do not shine through with SSAO ({different} of {total} pixels differ, worst {worst})");
        }

        toonNewScene();
        if (Directory.Exists(database.FullPath(AmbientTestFolder))) Directory.Delete(database.FullPath(AmbientTestFolder), true);
        if (File.Exists(database.FullPath(AmbientTestFolder) + ".meta")) File.Delete(database.FullPath(AmbientTestFolder) + ".meta");
        database.Refresh();
        for (int i = 0; i < 2; i++) yield return 0;
    }
}
