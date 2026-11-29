using System.Text.RegularExpressions;

namespace GameEngine.Editor;

// ==========================================================================
// v3.0 の確認 (--editor-test-section help) : ヘルプの HTML (Editor Manual / Developer Reference)
//   1. ファイル : exe の横の Docs/Manual・Docs/Reference に index.html がある / マニュアルの版がエディターの版と同じ
//   2. マニュアルの中身 : 章 (editor / loop / components) と、登録された全部のエンジンのコンポーネントの説明 (comp-型の名前) があり、
//      インスペクターに出る全部の欄の行 (data-field) がある。説明 (手で書いた物) の無いコンポーネントが無い
//      (コンポーネント / 欄を足して make_manual.py を動かし直し忘れると落ちる)
//   3. 窓 : Help の Editor Manual / Open Manual / Developer Reference で WebView2 の窓が開き、そのページ・場所が出る
//      (JavaScript で、ページのタイトルと、飛んだ先の要素があるかを見る) / ゲームのコンポーネントはコンポーネントの一覧へ / 閉じる
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> helpPages()
    {
        // ---------- 1. ファイル ----------
        var manualPath = HelpBrowser.PagePath(HelpBrowser.ManualPage);
        var referencePath = HelpBrowser.PagePath(HelpBrowser.ReferencePage);
        check(File.Exists(manualPath) && File.Exists(referencePath), $"help : Docs/Manual and Docs/Reference are next to the exe ({HelpBrowser.DocsFolder})");
        var manual = File.Exists(manualPath) ? File.ReadAllText(manualPath) : "";
        var reference = File.Exists(referencePath) ? File.ReadAllText(referencePath) : "";
        check(manual.Contains($"v{EngineInfo.Version}"), $"help : the manual was made for this version (v{EngineInfo.Version})");
        check(reference.Length > 100_000 && reference.Contains("<title"), $"help : the developer reference is a full page ({reference.Length / 1024} KB)");

        // ---------- 2. マニュアルの中身 ----------
        check(new[] { "top", "editor", "editor-shortcuts", "loop", "loop-steps", "loop-fixed", "loop-render", "components" }.All(id => manual.Contains($"id=\"{id}\"")),
              "help : the manual has the editor / frame loop / components chapters");
        var engineComponents = ComponentRegistry.KnownComponents().Where(c => !c.Hidden && c.Type.Assembly == typeof(World).Assembly).ToList();
        var missing = new List<string>();
        var missingFields = new List<string>();
        foreach (var component in engineComponents)
        {
            var anchor = EditorApp.ManualAnchor(component.Type);
            var start = manual.IndexOf($"id=\"{anchor}\"", StringComparison.Ordinal);
            if (start < 0) { missing.Add(component.Type.Name); continue; }
            var end = manual.IndexOf("</section>", start, StringComparison.Ordinal);
            var section = manual[start..(end < 0 ? manual.Length : end)];
            if (section.Contains("class=\"note missing\"")) missing.Add(component.Type.Name + " (no note)");
            foreach (var field in component.Fields.Where(f => !f.HideInInspector))
                if (!section.Contains($"data-field=\"{field.Name}\"")) missingFields.Add($"{component.Type.Name}.{field.Name}");
        }
        check(engineComponents.Count >= 20 && missing.Count == 0, $"help : every engine component ({engineComponents.Count}) has a manual section with a note{(missing.Count > 0 ? " - missing " + string.Join(", ", missing) : "")}");
        check(missingFields.Count == 0, $"help : every inspector field is in the manual tables{(missingFields.Count > 0 ? " - missing " + string.Join(", ", missingFields.Take(12)) : "")}");
        var documented = Regex.Matches(manual, "<section class=\"comp\" id=\"comp-(\\w+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        var stale = documented.Where(n => engineComponents.All(c => c.Type.Name != n)).ToList();
        check(stale.Count == 0, $"help : no manual section for a component that no longer exists{(stale.Count > 0 ? " - " + string.Join(", ", stale) : "")}");

        // ---------- 3. 窓 ----------
        var help = _app.Help;
        help.SuppressExternalBrowser = true;
        help.SuppressActivation = true;
        _app.OpenHelp(HelpBrowser.ManualPage);
        check(help.IsOpen, "help : Help > Editor Manual opens the help window");
        for (int i = 0; i < 900 && !(help.IsReady && help.NavigationCount > 0); i++) yield return 0;   // WebView2 の初期化 (初回は数秒)
        check(help.IsReady && help.LastError == null, $"help : WebView2 is ready{(help.LastError != null ? " - " + help.LastError : "")}");
        check(help.CurrentUrl?.EndsWith("Manual/index.html", StringComparison.OrdinalIgnoreCase) == true, $"help : the manual is shown ({help.CurrentUrl})");
        string? result = null;
        foreach (var step in runHelpScript("document.title + '|' + document.querySelectorAll('section.comp').length", r => result = r)) yield return step;
        check(result != null && result.Contains("マニュアル") && result.EndsWith($"|{engineComponents.Count}\""), $"help : the page script sees the title and {engineComponents.Count} component sections ({result})");

        // インスペクターの右クリック > Open Manual (エンジンのコンポーネント → その説明)
        var anchorName = _app.OpenManual(typeof(Rigidbody));
        for (int i = 0; i < 300 && help.CurrentUrl?.EndsWith("#" + anchorName) != true; i++) yield return 0;
        check(anchorName == "comp-Rigidbody" && help.CurrentUrl?.EndsWith("#comp-Rigidbody") == true, $"help : Open Manual jumps to the component ({help.CurrentUrl})");
        result = null;
        for (int tries = 0; tries < 60 && result != "true"; tries++)   // 飛んだ後に、その要素が画面の上の方に来るまで (読み込み / スクロールを待つ)
        {
            foreach (var step in runHelpScript("(function(){var e=document.getElementById('comp-Rigidbody');if(!e)return false;var r=e.getBoundingClientRect();return r.top>=-2&&r.top<window.innerHeight/2;})()", r => result = r)) yield return step;
            if (result != "true") for (int i = 0; i < 5; i++) yield return 0;
        }
        check(result == "true", $"help : the Rigidbody section is scrolled into view ({result})");

        // ゲームのコンポーネントは説明が無いので、コンポーネントの一覧へ
        var gameAnchor = _app.OpenManual(gameType("Spin"));
        for (int i = 0; i < 300 && help.CurrentUrl?.EndsWith("#components") != true; i++) yield return 0;
        check(gameAnchor == "components" && help.CurrentUrl?.EndsWith("#components") == true, $"help : a game component opens the component list ({help.CurrentUrl})");

        // 毎フレームの流れ (Help > Frame Loop)
        _app.OpenHelp(HelpBrowser.ManualPage, "loop");
        for (int i = 0; i < 300 && help.CurrentUrl?.EndsWith("#loop") != true; i++) yield return 0;
        check(help.CurrentUrl?.EndsWith("#loop") == true, "help : Help > Frame Loop jumps to the frame loop chapter");

        // Developer Reference (別のページ)
        var before = help.NavigationCount;
        _app.OpenHelp(HelpBrowser.ReferencePage);
        for (int i = 0; i < 600 && !(help.NavigationCount > before && help.CurrentUrl?.Contains("Reference/index.html") == true); i++) yield return 0;
        result = null;
        foreach (var step in runHelpScript("document.title", r => result = r)) yield return step;
        check(help.CurrentUrl?.Contains("Reference/index.html") == true && !string.IsNullOrEmpty(result) && result != "\"\"", $"help : Help > Developer Reference opens the reference ({result})");

        // 閉じる
        help.Close();
        for (int i = 0; i < 300 && help.IsOpen; i++) yield return 0;
        check(!help.IsOpen, "help : the help window closes");
        help.SuppressActivation = false;
        help.SuppressExternalBrowser = false;
    }

    // ヘルプの窓で JavaScript を動かして、結果が来るまで (フレームを回しながら) 待つ
    private IEnumerable<int> runHelpScript(string script, Action<string?> done)
    {
        var task = _app.Help.RunScriptForTest(script);
        for (int i = 0; i < 300 && !task.IsCompleted; i++) yield return 0;
        done(task.IsCompleted ? task.Result : "timeout");
    }
}
