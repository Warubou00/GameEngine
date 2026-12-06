using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v5.2 VX2 : VFX Editor の窓 (View > VFX Editor / Project で .vfx.json をダブルクリック / Inspector の「Open in VFX Editor」)
//   VfxEditor.cs         : 状態と操作 (開く / 閉じる / エミッター / モジュール / パラメーター / 元に戻す / 自動保存)
//   VfxEditor.Draw.cs    : 窓 (上 : パラメーター、左 : エミッターの列とモジュールのスタック、右 : 選んだモジュールの値、下 : プレビュー)
//   VfxEditor.Preview.cs : プレビュー (PreviewScene の窓だけに粒を描く Vfx.PlayPreview。▶ / ‖ / 1 フレーム / 最初から / 速さ / ループ / 種 / 熱の色)
//   値はアセットの物 (VisualEffectAsset) を直に変える (シーンの VisualEffect にもすぐ出る)。
//   元に戻す : 窓の中だけ (ShaderGraphWindow と同じ考え)。変えた後、何も触っていないフレームで JSON の写しを積む
//   自動保存 : 変えてから 0.75 秒後 (Ctrl+S ですぐ)。再生中は保存しない (止めるとファイルの値に戻る)
// ==========================================================================
public enum VfxModule
{
    // Spawn
    SpawnRate, SpawnBursts, SpawnTiming,
    // Initialize
    Shape, Velocity, Lifetime, Size, Color, Rotation,
    // Update
    Forces, Turbulence, Noise, SizeOverLife, ColorOverLife, Collision,
    External,   // v5.6 VX6 : 外からの力 (力の場の倍率 / ベクトル場 / SDF の面に集まる)
    Custom,   // v5.5 VX5 : 自分のモジュール (VFX のグラフ。Update の段に出す。Initialize の出力も同じグラフ)
    // Render
    Sprite, Flipbook,
    // Events (v5.7 VX7 : 粒の生まれた / 死んだ / 当たった時に、子のエミッター / 音 / OnVfxEvent)
    Events,
}

public sealed partial class VfxEditor
{
    private const double AutoSaveDelay = 0.75;

    private readonly EditorApp _app;
    private readonly Engine _engine;
    private readonly AssetDatabase _database;

    public bool IsOpen { get; private set; }
    public bool HasFocus { get; private set; }
    public string? Path { get; private set; }
    public VisualEffectAsset? Asset { get; private set; }
    public int SelectedEmitter;
    public VfxModule SelectedModule = VfxModule.SpawnRate;
    /// <summary>まだファイルに書いていない変更がある</summary>
    public bool Dirty => _dirtyAt >= 0;
    public int SaveCount { get; private set; }
    public string? Error { get; private set; }

    // 元に戻す (JSON の写し)
    private readonly List<string> _undo = new();
    private readonly List<string> _redo = new();
    private string _committed = "";
    private int _committedChange = -1;
    private double _dirtyAt = -1;
    // 切ったモジュールの前の値 (入れ直すと戻る)
    private readonly Dictionary<(VfxEmitter Emitter, VfxModule Module), object> _stash = new();

    internal VfxEditor(EditorApp app, Engine engine, AssetDatabase database)
    {
        _app = app;
        _engine = engine;
        _database = database;
    }

    // ---------- 開く / 閉じる ----------

    /// <summary>VFX を開く (アセットのパス)。読めなければ false</summary>
    public bool Open(string path)
    {
        VisualEffectAsset asset;
        try { asset = _engine.Assets.LoadVisualEffect(path); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine($"[VFX Editor] {path} : {ex.Message}");
            Error = ex.Message;
            return false;
        }
        if (IsOpen && Asset != null && !ReferenceEquals(asset, Asset)) SaveNow();
        IsOpen = true;
        Error = null;
        Path = path;
        Asset = asset;
        SelectedEmitter = Math.Clamp(SelectedEmitter, 0, Math.Max(0, asset.Emitters.Count - 1));
        _undo.Clear();
        _redo.Clear();
        _stash.Clear();
        _committed = asset.ToJson();
        _committedChange = asset.ChangeCount;
        _dirtyAt = -1;
        openPreview();
        restartPreview();
        return true;
    }

    /// <summary>窓だけ開く (何も選んでいない)</summary>
    public void OpenEmpty()
    {
        IsOpen = true;
        if (Asset == null) Error = "Double-click a .vfx.json in Project (or right-click > Create > Visual Effect).";
    }

    public void Close()
    {
        if (!IsOpen) return;
        SaveNow();
        closePreview();
        IsOpen = false;
        Asset = null;
        Path = null;
    }

    // ---------- 変更の記録 / 保存 ----------

    /// <summary>値を変えた (Changed を呼ぶ。プレビュー / LUT / シーンの物にすぐ出る)</summary>
    internal void Touch()
    {
        Asset?.Changed();
    }

    // 何も触っていないフレームで、変わっていたら写しを積む (毎フレーム)
    private void trackChanges()
    {
        if (Asset == null || Asset.ChangeCount == _committedChange) return;
        if (ImGui.IsAnyItemActive()) return;   // ドラッグの途中は 1 つにまとめる
        _committedChange = Asset.ChangeCount;
        var json = Asset.ToJson();
        if (json == _committed) return;
        _undo.Add(_committed);
        if (_undo.Count > 200) _undo.RemoveAt(0);
        _redo.Clear();
        _committed = json;
        _dirtyAt = ImGui.GetTime();
    }

    private void autoSave()
    {
        if (_dirtyAt < 0 || ImGui.GetTime() - _dirtyAt < AutoSaveDelay) return;
        SaveNow();
    }

    /// <summary>すぐ保存 (再生中は保存しない)</summary>
    public void SaveNow()
    {
        if (Asset == null || _dirtyAt < 0) return;
        if (_app.IsPlaying) return;
        try
        {
            _engine.Assets.SaveVisualEffect(Asset);
            SaveCount++;
            _dirtyAt = -1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine($"[VFX Editor] Save failed {Path} : {ex.Message}");
        }
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Undo()
    {
        if (Asset == null) return;
        trackChanges();
        if (_undo.Count == 0) return;
        _redo.Add(_committed);
        _committed = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        applyCommitted();
    }

    public void Redo()
    {
        if (Asset == null || _redo.Count == 0) return;
        _undo.Add(_committed);
        _committed = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        applyCommitted();
    }

    private void applyCommitted()
    {
        Asset!.SetJson(_committed);
        Asset.Changed();
        _committedChange = Asset.ChangeCount;
        _dirtyAt = ImGui.GetTime();
        SelectedEmitter = Math.Clamp(SelectedEmitter, 0, Math.Max(0, Asset.Emitters.Count - 1));
    }

    /// <summary>確認用 : 今の変更を写しに積む (フレームの終わりと同じ)</summary>
    internal void CommitForTest()
    {
        trackChanges();
    }

    /// <summary>確認用 : 自動保存の時間を過ぎた扱いにする</summary>
    internal void ExpireAutoSaveForTest()
    {
        if (_dirtyAt >= 0) _dirtyAt = Math.Max(0.0, ImGui.GetTime() - AutoSaveDelay - 1.0);
        autoSave();
    }

    // ---------- エミッター ----------

    public VfxEmitter? Emitter => Asset != null && SelectedEmitter >= 0 && SelectedEmitter < Asset.Emitters.Count ? Asset.Emitters[SelectedEmitter] : null;

    public static readonly string[] Templates = { "Empty", "Fire", "Smoke", "Sparks", "Trail", "Beam", "Debris" };   // v5.3 : Trail / Beam / Debris

    /// <summary>エミッターを足す (見本の形)。足した物を選ぶ</summary>
    public VfxEmitter? AddEmitter(string template)
    {
        if (Asset == null) return null;
        var emitter = CreateTemplate(template);
        var names = Asset.Emitters.Select(e => e.Name).ToHashSet();
        var name = emitter.Name;
        for (int i = 2; names.Contains(name); i++) name = $"{emitter.Name} {i}";
        emitter.Name = name;
        Asset.Emitters.Add(emitter);
        SelectedEmitter = Asset.Emitters.Count - 1;
        SelectedModule = VfxModule.SpawnRate;
        Touch();
        return emitter;
    }

    public void DuplicateEmitter(int index)
    {
        if (Asset == null || index < 0 || index >= Asset.Emitters.Count) return;
        var copy = VisualEffectAsset.FromJson(new VisualEffectAsset { Emitters = { Asset.Emitters[index] } }.ToJson()).Emitters[0];
        copy.Name = $"{copy.Name} Copy";
        Asset.Emitters.Insert(index + 1, copy);
        SelectedEmitter = index + 1;
        Touch();
    }

    public void RemoveEmitter(int index)
    {
        if (Asset == null || index < 0 || index >= Asset.Emitters.Count) return;
        Asset.Emitters.RemoveAt(index);
        SelectedEmitter = Math.Clamp(SelectedEmitter >= index ? SelectedEmitter - 1 : SelectedEmitter, 0, Math.Max(0, Asset.Emitters.Count - 1));
        Touch();
    }

    /// <summary>順を替える (from を to の場所へ)</summary>
    public void MoveEmitter(int from, int to)
    {
        if (Asset == null || from < 0 || from >= Asset.Emitters.Count || to < 0 || to >= Asset.Emitters.Count || from == to) return;
        var e = Asset.Emitters[from];
        Asset.Emitters.RemoveAt(from);
        Asset.Emitters.Insert(to, e);
        SelectedEmitter = to;
        Touch();
    }

    public static VfxEmitter CreateTemplate(string template)
    {
        switch (template)
        {
            case "Fire":
                return new VfxEmitter
                {
                    Name = "Fire",
                    Spawn = new VfxSpawn { Rate = 40.0f },
                    Initialize = new VfxInitialize
                    {
                        Shape = VfxShape.Disc, Radius = 0.25f, Speed = new VfxFloat(0.6f, 1.2f), Lifetime = new VfxFloat(0.6f, 1.0f), Size = new VfxFloat(0.18f, 0.3f),
                        Color = new VfxColor(new Vector4(4.0f, 1.6f, 0.4f, 1.0f)), Rotation = new VfxFloat(0, 360),
                    },
                    Update = new VfxUpdate
                    {
                        Gravity = new VfxVector3(new Vector3(0, 0.8f, 0)), Drag = 0.6f, NoiseStrength = 1.2f, NoiseFrequency = 1.6f, NoiseScroll = 1.0f,
                        SizeOverLife = new VfxCurve(VfxCurveMode.Smooth, (0, 0.6f), (0.3f, 1.0f), (1, 0.1f)),
                        ColorOverLife = new VfxGradient((0, new Vector4(1, 1, 1, 0)), (0.15f, Vector4.One), (0.6f, new Vector4(1, 0.4f, 0.2f, 0.8f)), (1, new Vector4(0.6f, 0.1f, 0.05f, 0))),
                    },
                    Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, Facing = VfxFacing.Camera, SoftDistance = 0.2f },
                };
            case "Smoke":
                return new VfxEmitter
                {
                    Name = "Smoke",
                    Spawn = new VfxSpawn { Rate = 8.0f },
                    Initialize = new VfxInitialize
                    {
                        Shape = VfxShape.Disc, Radius = 0.3f, Speed = new VfxFloat(0.3f, 0.6f), Lifetime = new VfxFloat(2.5f, 3.5f), Size = new VfxFloat(0.3f, 0.5f),
                        Color = new VfxColor(new Vector4(0.25f, 0.25f, 0.27f, 0.5f)), Rotation = new VfxFloat(0, 360), AngularVelocity = new VfxFloat(-20, 20),
                    },
                    Update = new VfxUpdate
                    {
                        Gravity = new VfxVector3(new Vector3(0.1f, 0.3f, 0)), Drag = 0.3f, NoiseStrength = 0.4f, NoiseFrequency = 0.8f, NoiseScroll = 0.3f,
                        SizeOverLife = new VfxCurve(VfxCurveMode.Smooth, (0, 0.6f), (1, 2.2f)),
                        ColorOverLife = new VfxGradient((0, new Vector4(1, 1, 1, 0)), (0.2f, Vector4.One), (1, new Vector4(1, 1, 1, 0))),
                    },
                    Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Alpha, Facing = VfxFacing.Camera, SoftDistance = 0.5f },
                };
            case "Sparks":
            {
                var sparks = VisualEffectAsset.CreateDefault().Emitters[0];
                // 見本のパラメーター (Rate / Tint) はこのアセットに無いかもしれないので、値にしておく
                sparks.Spawn.Rate = new VfxFloat(40.0f);
                sparks.Initialize.Color = new VfxColor(sparks.Initialize.Color.Value);
                sparks.Name = "Sparks";
                return sparks;
            }
            // v5.3 VX3 : 軌跡 (動いた 1 m に出す点をつなぐ帯) / ビーム (端点の間の揺れる帯) / 破片 (メッシュ)
            case "Trail":
                return new VfxEmitter
                {
                    Name = "Trail",
                    Spawn = new VfxSpawn { Rate = 0.0f, PerDistance = 30.0f },
                    Initialize = new VfxInitialize
                    {
                        Shape = VfxShape.Point, Speed = 0.0f, Lifetime = 0.4f, Size = 0.12f,
                        Color = new VfxColor(new Vector4(2.0f, 1.4f, 0.6f, 1.0f)),
                    },
                    Update = new VfxUpdate { SizeOverLife = VfxCurve.Linear(1.0f, 0.2f), ColorOverLife = VfxGradient.FadeOut() },
                    Render = new VfxRender { Type = VfxRenderType.Ribbon, Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, SoftDistance = 0.0f },
                };
            case "Beam":
                return new VfxEmitter
                {
                    Name = "Beam",
                    Spawn = new VfxSpawn { Rate = 18.0f },
                    Initialize = new VfxInitialize
                    {
                        Shape = VfxShape.Beam, BeamEnd = new VfxVector3(new Vector3(0.0f, 0.0f, 3.0f)), BeamSegments = 16, BeamJitter = 0.18f,
                        Speed = 0.0f, Lifetime = new VfxFloat(0.05f, 0.09f), Size = 0.035f,
                        Color = new VfxColor(new Vector4(1.6f, 2.4f, 6.0f, 1.0f)),
                    },
                    Update = new VfxUpdate { ColorOverLife = new VfxGradient((0, Vector4.One), (1, new Vector4(1, 1, 1, 0.2f))) },
                    Render = new VfxRender { Type = VfxRenderType.Ribbon, Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, SoftDistance = 0.0f },
                };
            case "Debris":
                return new VfxEmitter
                {
                    Name = "Debris",
                    Spawn = new VfxSpawn { Rate = 0.0f, Duration = 2.0f, Loop = true, Bursts = { new VfxBurst { Time = 0.0f, Count = 24.0f } } },
                    Initialize = new VfxInitialize
                    {
                        Shape = VfxShape.Sphere, Radius = 0.1f, VelocityMode = VfxVelocityMode.Outward,
                        Speed = new VfxFloat(1.5f, 3.5f), Lifetime = new VfxFloat(1.4f, 1.9f), Size = new VfxFloat(0.05f, 0.1f),
                        Color = new VfxColor(new Vector4(0.55f, 0.5f, 0.45f, 1.0f)),
                        Rotation = new VfxFloat(0.0f, 360.0f), AngularVelocity = new VfxFloat(-540.0f, 540.0f),
                    },
                    Update = new VfxUpdate { Gravity = new VfxVector3(new Vector3(0.0f, -9.8f, 0.0f)), Drag = 0.2f, Collision = VfxCollisionMode.Bounce, Restitution = 0.35f },
                    Render = new VfxRender { Type = VfxRenderType.Mesh, Mesh = "builtin:Cube", Blend = VfxBlend.Opaque, SoftDistance = 0.0f },
                };
            default:
                return new VfxEmitter
                {
                    Name = "Emitter",
                    Initialize = new VfxInitialize { Shape = VfxShape.Sphere, Radius = 0.2f, Speed = new VfxFloat(0.5f, 1.0f), Size = 0.08f },
                    Update = new VfxUpdate { ColorOverLife = VfxGradient.FadeOut() },
                };
        }
    }

    // ---------- パラメーター ----------

    public VfxParameter AddParameter(VfxParameterType type)
    {
        var names = Asset!.Parameters.Select(p => p.Name).ToHashSet();
        var name = type.ToString();
        for (int i = 2; names.Contains(name); i++) name = $"{type}{i}";
        var p = new VfxParameter { Name = name, Type = type, Value = type == VfxParameterType.Color ? Vector4.One : type == VfxParameterType.Float ? new Vector4(1, 0, 0, 0) : Vector4.Zero };
        Asset.Parameters.Add(p);
        Touch();
        return p;
    }

    public void RemoveParameter(int index)
    {
        if (Asset == null || index < 0 || index >= Asset.Parameters.Count) return;
        Asset.Parameters.RemoveAt(index);
        Touch();
    }

    // ---------- モジュール ----------

    public static string StageOf(VfxModule m) => m switch
    {
        VfxModule.Events         => "Events",   // v5.7
        <= VfxModule.SpawnTiming => "Spawn",
        <= VfxModule.Rotation    => "Initialize",
        <= VfxModule.Custom      => "Update",
        _                        => "Render",
    };

    public static string NameOf(VfxModule m) => m switch
    {
        VfxModule.SpawnRate     => "Spawn Rate",
        VfxModule.SpawnBursts   => "Bursts",
        VfxModule.SpawnTiming   => "Duration / Loop / Delay",
        VfxModule.Shape         => "Shape",
        VfxModule.Velocity      => "Velocity",
        VfxModule.Lifetime      => "Lifetime",
        VfxModule.Size          => "Size",
        VfxModule.Color         => "Color",
        VfxModule.Rotation      => "Rotation",
        VfxModule.Forces        => "Gravity / Drag",
        VfxModule.Turbulence    => "Turbulence",
        VfxModule.Noise         => "Curl Noise",
        VfxModule.SizeOverLife  => "Size over Life",
        VfxModule.ColorOverLife => "Color over Life",
        VfxModule.Collision     => "Collision",
        VfxModule.External      => "External Forces",   // v5.6
        VfxModule.Custom        => "Custom (VFX Graph)",   // v5.5
        VfxModule.Events        => "Events",   // v5.7
        VfxModule.Sprite        => "Renderer",   // v5.3 : Sprite / Ribbon / Mesh (以前は "Sprite")
        _                       => "Flipbook",
    };

    /// <summary>切れるモジュール (チェックで入 / 切。「+ Module」で足す)</summary>
    public static bool IsOptional(VfxModule m) => m is VfxModule.SpawnBursts or VfxModule.Turbulence or VfxModule.Noise or VfxModule.SizeOverLife
        or VfxModule.ColorOverLife or VfxModule.Collision or VfxModule.Flipbook or VfxModule.Custom or VfxModule.External or VfxModule.Events;

    /// <summary>入っているか (切れない物はいつも true)</summary>
    public static bool IsEnabled(VfxEmitter e, VfxModule m) => m switch
    {
        VfxModule.SpawnBursts   => e.Spawn.Bursts.Count > 0,
        VfxModule.Turbulence    => e.Update.Turbulence > 0.0f,
        VfxModule.Noise         => e.Update.NoiseStrength != 0.0f,
        VfxModule.SizeOverLife  => e.Update.SizeOverLife != null,
        VfxModule.ColorOverLife => e.Update.ColorOverLife != null,
        VfxModule.Collision     => e.Update.Collision != VfxCollisionMode.None,
        VfxModule.Custom        => e.Custom != null,   // v5.5
        VfxModule.External      => e.Update.Forces != null,   // v5.6
        VfxModule.Events        => e.Events is { Count: > 0 },   // v5.7
        VfxModule.Flipbook      => e.Render.Columns * e.Render.Rows > 1 || e.Render.FlipbookMode != VfxFlipbookMode.None,
        _                       => true,
    };

    /// <summary>モジュールを入れる / 切る (切る時は前の値を覚え、入れ直すと戻す)</summary>
    public void SetModuleEnabled(VfxEmitter e, VfxModule m, bool enabled)
    {
        if (!IsOptional(m) || IsEnabled(e, m) == enabled) return;
        var key = (e, m);
        if (!enabled)
        {
            switch (m)
            {
                case VfxModule.SpawnBursts:   _stash[key] = new List<VfxBurst>(e.Spawn.Bursts); e.Spawn.Bursts.Clear(); break;
                case VfxModule.Turbulence:    _stash[key] = e.Update.Turbulence; e.Update.Turbulence = 0.0f; break;
                case VfxModule.Noise:         _stash[key] = e.Update.NoiseStrength; e.Update.NoiseStrength = 0.0f; break;
                case VfxModule.SizeOverLife:  _stash[key] = e.Update.SizeOverLife!; e.Update.SizeOverLife = null; break;
                case VfxModule.ColorOverLife: _stash[key] = e.Update.ColorOverLife!; e.Update.ColorOverLife = null; break;
                case VfxModule.Collision:     _stash[key] = e.Update.Collision; e.Update.Collision = VfxCollisionMode.None; break;
                case VfxModule.Custom:        _stash[key] = e.Custom!; e.Custom = null; break;   // v5.5
                case VfxModule.External:      _stash[key] = e.Update.Forces!; e.Update.Forces = null; break;   // v5.6
                case VfxModule.Events:        _stash[key] = e.Events!; e.Events = null; break;   // v5.7
                case VfxModule.Flipbook:      _stash[key] = (e.Render.Columns, e.Render.Rows, e.Render.Frames, e.Render.FlipbookMode); e.Render.Columns = e.Render.Rows = 1; e.Render.Frames = 0; e.Render.FlipbookMode = VfxFlipbookMode.None; break;
            }
        }
        else
        {
            _stash.Remove(key, out var old);
            switch (m)
            {
                case VfxModule.SpawnBursts:   e.Spawn.Bursts.AddRange(old as List<VfxBurst> ?? new List<VfxBurst> { new() { Time = 0.0f, Count = 20.0f } }); break;
                case VfxModule.Turbulence:    e.Update.Turbulence = old is float t && t > 0 ? t : 2.0f; break;
                case VfxModule.Noise:         e.Update.NoiseStrength = old is float n && n != 0 ? n : 1.0f; break;
                case VfxModule.SizeOverLife:  e.Update.SizeOverLife = old as VfxCurve ?? new VfxCurve(VfxCurveMode.Smooth, (0, 1), (1, 0)); break;
                case VfxModule.ColorOverLife: e.Update.ColorOverLife = old as VfxGradient ?? VfxGradient.FadeOut(); break;
                case VfxModule.Collision:     e.Update.Collision = old is VfxCollisionMode c && c != VfxCollisionMode.None ? c : VfxCollisionMode.Bounce; break;
                case VfxModule.Custom:        e.Custom = old as VfxCustom ?? new VfxCustom(); break;   // v5.5
                case VfxModule.External:      e.Update.Forces = old as VfxForces ?? new VfxForces(); break;   // v5.6
                case VfxModule.Events:        e.Events = old as List<VfxEventTrigger> ?? new List<VfxEventTrigger> { new() }; break;   // v5.7
                case VfxModule.Flipbook:
                    if (old is ValueTuple<int, int, int, VfxFlipbookMode> f) { (e.Render.Columns, e.Render.Rows, e.Render.Frames, e.Render.FlipbookMode) = f; }
                    else { e.Render.Columns = e.Render.Rows = 2; e.Render.FlipbookMode = VfxFlipbookMode.OverLife; }
                    break;
            }
        }
        Touch();
    }

    /// <summary>モジュールの問題 (赤で出す)。無ければ null</summary>
    public string? ProblemOf(VfxEmitter e, VfxModule m)
    {
        if (Asset == null) return null;
        string? param(string? name, VfxParameterType type) =>
            name == null ? null : Asset.Parameters.Any(p => p.Name == name && p.Type == type) ? null : $"Parameter \"{name}\" ({type}) is missing.";
        switch (m)
        {
            case VfxModule.SpawnRate:
                if (param(e.Spawn.Rate.Param, VfxParameterType.Float) is { } a) return a;
                if (param(e.Spawn.PerDistance.Param, VfxParameterType.Float) is { } b) return b;
                if (e.Spawn.FromEvent)   // v5.7 : 親のイベントからだけ出す
                    return Asset.Emitters.Any(x => x.Events?.Any(t => t.Emitter == e.Name) == true) ? null : "Spawn from Event : no emitter's Events spawn this emitter.";
                if (e.Spawn.Rate.Param == null && e.Spawn.Rate.Max <= 0 && e.Spawn.PerDistance.Param == null && e.Spawn.PerDistance.Max <= 0 && e.Spawn.Bursts.Count == 0)
                    return "Nothing is spawned (Rate, Per Distance and Bursts are all 0).";
                if (e.EnabledParam.Length > 0 && param(e.EnabledParam, VfxParameterType.Bool) is { } c) return c;
                return null;
            case VfxModule.SpawnBursts:
                foreach (var burst in e.Spawn.Bursts) if (param(burst.Count.Param, VfxParameterType.Float) is { } p) return p;
                return null;
            case VfxModule.Velocity:  return param(e.Initialize.Speed.Param, VfxParameterType.Float);
            case VfxModule.Lifetime:
                if (param(e.Initialize.Lifetime.Param, VfxParameterType.Float) is { } l) return l;
                return e.Initialize.Lifetime.Param == null && e.Initialize.Lifetime.Max <= 0 ? "Lifetime must be greater than 0." : null;
            case VfxModule.Size:      return param(e.Initialize.Size.Param, VfxParameterType.Float);
            case VfxModule.Color:     return param(e.Initialize.Color.Param, VfxParameterType.Color) ?? param(e.Initialize.Color2?.Param, VfxParameterType.Color);
            case VfxModule.Rotation:  return param(e.Initialize.Rotation.Param, VfxParameterType.Float) ?? param(e.Initialize.AngularVelocity.Param, VfxParameterType.Float);
            case VfxModule.Forces:    return param(e.Update.Gravity.Param, VfxParameterType.Vector3);
            case VfxModule.Shape:     return e.Initialize.Shape == VfxShape.Beam ? param(e.Initialize.BeamEnd.Param, VfxParameterType.Vector3) : null;
            case VfxModule.Sprite:
                if (e.Render.Texture.Length > 0 && _database.Find(e.Render.Texture) == null) return $"Texture \"{e.Render.Texture}\" is not in the project.";
                // v5.3 VX3 : メッシュが無い / プリミティブでもプロジェクトの物でもない
                if (e.Render.Type == VfxRenderType.Mesh)
                {
                    if (e.Render.Mesh.Length == 0) return "Mesh is empty.";
                    if (!Primitives.IsPrimitive(e.Render.Mesh) && _database.Find(e.Render.Mesh) == null) return $"Mesh \"{e.Render.Mesh}\" is not in the project.";
                }
                if (e.Render.Type != VfxRenderType.Mesh && e.Render.Blend == VfxBlend.Opaque) return "Opaque is for Mesh only (drawn as Alpha).";
                // v5.4 VX4
                if (e.Render.Type == VfxRenderType.Mesh && e.Render.Blend == VfxBlend.Distortion) return "Distortion is for Sprite / Ribbon only (Mesh is not drawn).";
                if (e.Render.Lighting == VfxLighting.Lit && e.Render.NormalMap.Length > 0 && _database.Find(e.Render.NormalMap) == null) return $"Normal map \"{e.Render.NormalMap}\" is not in the project.";
                if (e.Render.Type != VfxRenderType.Mesh && e.Render.Blend != VfxBlend.Distortion && e.Render.Shader.Length > 0)
                {
                    if (_database.Find(e.Render.Shader) == null) return $"Shader \"{e.Render.Shader}\" is not in the project.";
                }
                return null;
            case VfxModule.Collision:   // v5.6 VX6
                return e.Update.Collide is { With: VfxCollideWith.None } ? "Nothing to collide with (choose Depth, Colliders or SDF)." : null;
            case VfxModule.External:    // v5.6 VX6
                if (e.Update.Forces is { VectorField.Length: > 0 } forces && VfxVectorFields.KindOf(forces.VectorField) == null)
                    return $"Unknown vector field \"{forces.VectorField}\" (builtin:{string.Join(" / builtin:", VfxVectorFields.Kinds)}).";
                return null;
            case VfxModule.Events:   // v5.7 VX7
            {
                if (e.Events is not { } events) return null;
                var links = 0;
                foreach (var t in events)
                {
                    if (t.On == VfxEventKind.Collision && e.Update.Collision == VfxCollisionMode.None) return "Collision events need the Collision module.";
                    if (!t.HasChild && !t.IsCpu) return $"{t.On} : nothing happens (choose a child emitter, a sound or Notify).";
                    if (t.Sound.Length > 0 && _database.Find(t.Sound) == null) return $"Sound event \"{t.Sound}\" is not in the project.";
                    if (!t.HasChild) continue;
                    links++;
                    var child = Asset.Emitters.FirstOrDefault(x => x.Name == t.Emitter);
                    if (child == null) return $"Child emitter \"{t.Emitter}\" is not in this effect.";
                    if (child.Render.Type == VfxRenderType.Ribbon) return $"Child emitter \"{t.Emitter}\" is a Ribbon (ribbons are not spawned by events).";
                }
                return links > VfxEventTrigger.MaxChildEmitters ? $"Only {VfxEventTrigger.MaxChildEmitters} child emitters per emitter (the rest are ignored)." : null;
            }
            case VfxModule.Custom:   // v5.5 VX5
            {
                if (e.Custom is not { } custom) return null;
                if (custom.Graph.Length == 0) return "Choose a VFX graph (.vfxgraph.json).";
                if (_database.Find(custom.Graph) == null) return $"VFX graph \"{custom.Graph}\" is not in the project.";
                if (_engine.Assets.TryLoadVfxGraph(custom.Graph) is { Error: { } error } graph)
                    return $"The graph has errors{(graph.Kernel != 0 ? " (the last good version runs)" : "")} : {Inspector.firstErrors(error).Split('\n')[0]}";
                return null;
            }
            default: return null;
        }
    }

    /// <summary>エミッターのどれかのモジュールに問題があるか</summary>
    public bool HasProblem(VfxEmitter e) => Enum.GetValues<VfxModule>().Any(m => IsEnabled(e, m) && ProblemOf(e, m) != null);
}
