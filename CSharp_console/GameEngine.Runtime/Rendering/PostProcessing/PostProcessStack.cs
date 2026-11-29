using System.Numerics;

namespace GameEngine.Rendering;

// ==========================================================================
// v2.5 : カメラ 1 台分のポストエフェクト (RenderPipeline が 1 つ持つ)
//   Prepare : そのカメラに効くプロファイル (カメラの物 + Volume) を混ぜて、エフェクトごとの値を決める (毎フレーム。値が変わった時だけ Settings へ書く)
//   Run     : 差し込む所 (PostEffectPoint) の有効なエフェクトを順に積む (読む絵 → 一時的な絵 → … → 最後は渡された描画先)
//   一時的な絵 (GetTemporary) は形式 × 倍率ごとに使い回す。使わなくなった物は 300 フレーム後に消す
//   強さ 0 / プロファイルに無いエフェクトはパスもレンダーターゲットも作らない
// ==========================================================================
public sealed class PostProcessStack : IDisposable
{
    private sealed class Slot
    {
        public required PostEffectDefinition Definition;
        public required PostEffect Effect;
        public required PostEffectSettings Settings;
        public required float[] Values;
        public required float[] Applied;
        public required string?[] Strings;
        public required string?[] AppliedStrings;
        public bool Used;      // このフレームのプロファイルにある
        public bool Active;    // このフレームに描く
        public bool Fresh = true;   // まだ Settings へ書いていない
        public bool Broken;    // 例外を出した (このカメラでは以後使わない)
        public long LastUsed;
    }

    private sealed class Temp
    {
        public required RenderTexture Texture;
        public required RenderTextureFormat Format;
        public required float Scale;
        public bool InUse;
        public long LastUsed;
    }

    private readonly List<Slot> _slots = new();
    private readonly List<Slot>[] _byPoint = [new(), new(), new(), new()];
    private readonly List<Temp> _pool = new();
    private readonly PostEffectContext _context;
    private readonly List<Temp> _effectTemps = new();   // 今描いているエフェクトが借りた物 (描き終わったら返す)
    private int _registryVersion = -1;
    private int _tempSerial;
    private UberValues _uber;
    private bool _enabled;
    private GraphicsSettings? _graphics;

    private static readonly string[] PointPassNames =
        ["Post Process (After Opaque)", "Post Process (Before Tonemap)", "Post Process (After Tonemap)", "Post Process (After AA)"];

    public PostProcessStack()
    {
        _context = new PostEffectContext(this);
    }

    internal ref readonly UberValues Uber => ref _uber;

    /// <summary>このカメラのポストエフェクトが有効か (カメラの PostProcessing / Graphics.PostEffectsEnabled / DepthOnly でない)</summary>
    public bool Enabled => _enabled;

    /// <summary>v2.6 : このカメラに効いているプロファイルの数 (カメラの物 + 入っている Volume。0 ならエフェクトは何も無い)</summary>
    public int ProfileCount { get; private set; }

    /// <summary>v2.6 : カメラの PostProcessing (false ならプロファイルを見ない)</summary>
    public bool CameraPostProcessing { get; private set; } = true;

    /// <summary>v2.6 : このフレームに描くエフェクトの数 (強さ 0 などで描かない物は数えない)</summary>
    public int ActiveEffectCount { get; private set; }

    /// <summary>このフレームに描くエフェクトの名前 (確認用。差し込む所の順)</summary>
    public IEnumerable<string> ActiveEffects
    {
        get
        {
            foreach (var list in _byPoint)
                foreach (var slot in list)
                    if (slot.Active) yield return slot.Definition.Name;
        }
    }

    /// <summary>名前のエフェクトの、このフレームの値 (確認用。プロファイルに無ければ null)</summary>
    public PostEffectSettings? GetSettings(string name)
    {
        foreach (var slot in _slots) if (slot.Used && slot.Definition.Name == name) return slot.Settings;
        return null;
    }

    /// <summary>今ある一時的な絵の数 (確認用 : 使い回されているか)</summary>
    public int TemporaryCount => _pool.Count;

    // ---------------------------------------------------------------------
    // 1. 混ぜる
    // ---------------------------------------------------------------------

    internal void Prepare(GraphicsSettings graphics, PostProcessLayers? layers, bool enabled)
    {
        _graphics = graphics;
        var frame = Time.FrameCount;
        // DLL を読み直した / シェーダーの @param が変わった : 古い定義のエフェクトを捨てる
        if (_registryVersion != PostEffectRegistry.Version)
        {
            _registryVersion = PostEffectRegistry.Version;
            for (int i = _slots.Count - 1; i >= 0; i--) if (_slots[i].Definition.Retired) removeSlot(i);
        }
        foreach (var slot in _slots) { slot.Used = false; slot.Active = false; }
        _uber = default;
        _enabled = enabled;   // v2.7 : プロファイルが無くても Implicit のエフェクト (Object Outline) は描く (以前はプロファイルが 1 つも無ければ何もしなかった)
        // v2.6 : エディターの「Post FX」の横に理由を出すため (掛けるかどうかに関係なく数える)
        ProfileCount = layers?.Count ?? 0;
        CameraPostProcessing = layers?.Enabled ?? true;
        ActiveEffectCount = 0;

        if (_enabled)
        {
            // v2.7 : プロファイルに無くても使うエフェクト (既定の値から始まり、プロファイルにあれば上書きされる)
            foreach (var definition in PostEffectRegistry.Implicit)
            {
                var slot = getSlot(definition);
                if (slot == null || slot.Broken || slot.Used) continue;
                slot.Used = true;
                Array.Copy(definition.Layout.Defaults, slot.Values, slot.Values.Length);
                Array.Copy(definition.Layout.DefaultStrings, slot.Strings, slot.Strings.Length);
            }
            for (int l = 0; l < (layers?.Count ?? 0); l++)
            {
                var (profile, weight) = layers![l];
                if (weight <= 0.0f) continue;
                foreach (var entry in profile.Effects)
                {
                    if (!entry.Enabled) continue;
                    var definition = resolve(profile, entry);
                    if (definition == null) continue;
                    var slot = getSlot(definition);
                    if (slot == null || slot.Broken) continue;
                    if (!slot.Used)
                    {
                        slot.Used = true;
                        Array.Copy(definition.Layout.Defaults, slot.Values, slot.Values.Length);
                        Array.Copy(definition.Layout.DefaultStrings, slot.Strings, slot.Strings.Length);
                    }
                    definition.Layout.Blend(slot.Values, slot.Strings, entry.ResolvedValues!, entry.ResolvedStrings!, entry.ResolvedMask!, Math.Min(weight, 1.0f));
                }
            }
            foreach (var slot in _slots)
            {
                if (!slot.Used) continue;
                slot.LastUsed = frame;
                if (slot.Broken) continue;
                try
                {
                    slot.Definition.Layout.Apply(slot.Values, slot.Strings, slot.Applied, slot.AppliedStrings, slot.Settings, slot.Fresh);
                    slot.Fresh = false;
                    slot.Effect.Graphics = graphics;   // v2.6 : God Ray が平行光源の有無を見る
                    slot.Active = slot.Effect.IsActiveInternal(slot.Settings);
                }
                catch (Exception ex) { broken(slot, ex); continue; }
                if (slot.Active) ActiveEffectCount++;
                if (slot.Active && slot.Effect is IUberPostEffect uber) uber.WriteUber(ref _uber, slot.Settings);
            }
        }

        // しばらく使っていないエフェクト / 一時的な絵を捨てる
        for (int i = _slots.Count - 1; i >= 0; i--) if (!_slots[i].Used && frame - _slots[i].LastUsed > 300) removeSlot(i);
        for (int i = _pool.Count - 1; i >= 0; i--)
        {
            if (_pool[i].InUse || frame - _pool[i].LastUsed <= 300) continue;
            graphics.RetireTexture(_pool[i].Texture);
            _pool.RemoveAt(i);
        }
    }

    // プロファイルの 1 つのエフェクト → 定義と上書きの値 (プロファイルが変わった時だけ作り直す)
    private static PostEffectDefinition? resolve(PostProcessProfile profile, PostProcessProfileEffect entry)
    {
        var cached = entry.ResolvedDefinition;
        if (entry.ResolvedVersion == profile.Version && entry.ResolvedLayoutVersion == PostEffectRegistry.Version && (cached == null || !cached.Retired)) return cached;
        var definition = PostEffectRegistry.Resolve(entry);
        entry.ResolvedVersion = profile.Version;
        entry.ResolvedLayoutVersion = PostEffectRegistry.Version;
        entry.ResolvedDefinition = definition;
        if (definition == null) return null;
        var layout = definition.Layout;
        var values  = (float[])layout.Defaults.Clone();
        var strings = (string?[])layout.DefaultStrings.Clone();
        var mask    = new bool[layout.Fields.Length];
        foreach (var (name, node) in entry.Overrides)
        {
            var index = layout.IndexOf(name);
            if (index >= 0 && SettingsLayout.FromJson(layout.Fields[index], node, values, strings)) mask[index] = true;
        }
        entry.ResolvedValues = values;
        entry.ResolvedStrings = strings;
        entry.ResolvedMask = mask;
        return definition;
    }

    private Slot? getSlot(PostEffectDefinition definition)
    {
        foreach (var s in _slots) if (s.Definition == definition) return s;
        PostEffect effect;
        try { effect = definition.CreateEffect(); }
        catch (Exception ex)
        {
            Console.WriteLine($"[PostEffect] Failed to create {definition.Name} : {ex.Message}");
            return null;
        }
        var layout = definition.Layout;
        var slot = new Slot
        {
            Definition = definition, Effect = effect, Settings = definition.CreateSettings(),
            Values = new float[layout.FloatCount], Applied = new float[layout.FloatCount],
            Strings = new string?[layout.StringCount], AppliedStrings = new string?[layout.StringCount],
        };
        _slots.Add(slot);
        var list = _byPoint[(int)definition.Point];
        list.Add(slot);
        list.Sort((a, b) => a.Definition.Order != b.Definition.Order ? a.Definition.Order.CompareTo(b.Definition.Order)
                                                                       : string.CompareOrdinal(a.Definition.Name, b.Definition.Name));
        return slot;
    }

    private void removeSlot(int index)
    {
        var slot = _slots[index];
        _slots.RemoveAt(index);
        _byPoint[(int)slot.Definition.Point].Remove(slot);
        try { slot.Effect.Dispose(); }
        catch (Exception ex) { Console.WriteLine($"[PostEffect] {slot.Definition.Name}.Dispose failed : {ex.Message}"); }
    }

    private static void broken(Slot slot, Exception ex)
    {
        slot.Broken = true;
        slot.Active = false;
        Console.WriteLine($"[PostEffect] {slot.Definition.Name} stopped on this camera : {ex}");
    }

    // ---------------------------------------------------------------------
    // 2. 描く
    // ---------------------------------------------------------------------

    /// <summary>差し込む所 point に描くエフェクトがあるか</summary>
    public bool HasActive(PostEffectPoint point)
    {
        if (!_enabled) return false;
        foreach (var slot in _byPoint[(int)point])
            if (slot.Active && slot.Effect is not IUberPostEffect) return true;
        return false;
    }

    /// <summary>
    /// 差し込む所 point のエフェクトを順に積む。source を読み、最後の結果を返す (destination を渡すと最後のエフェクトがそこへ描く)。
    /// 返した一時的な絵は EndCamera まで使える
    /// </summary>
    public RenderTexture Run(RenderCommandBuffer cmd, PostEffectPoint point, RenderTexture source, RenderTexture? destination = null, RenderTexture? normal = null)
    {
        if (!HasActive(point)) return source;
        var hdr = point is PostEffectPoint.AfterOpaque or PostEffectPoint.BeforeTonemap;
        var list = _byPoint[(int)point];
        var last = -1;
        for (int i = 0; i < list.Count; i++) if (list[i].Active && list[i].Effect is not IUberPostEffect) last = i;

        using var pointPass = cmd.BeginPass(PointPassNames[(int)point]);
        var current = source;
        Temp? currentTemp = null;
        for (int i = 0; i <= last; i++)
        {
            var slot = list[i];
            if (!slot.Active || slot.Effect is IUberPostEffect) continue;
            Temp? targetTemp = null;
            RenderTexture target;
            if (i == last && destination != null) target = destination;
            else
            {
                targetTemp = acquire(hdr ? RenderTextureFormat.RGBA16F : RenderTextureFormat.RGBA8, 1.0f);
                target = targetTemp.Texture;
            }
            _context.Begin(cmd, point, current, target, normal, hdr, _graphics!);
            using (cmd.BeginPass(slot.Definition.Name))
            {
                try { slot.Effect.RenderInternal(_context, slot.Settings); }
                catch (Exception ex)
                {
                    broken(slot, ex);
                    // 描けなかった : 前の絵をそのまま写す (描画先が空にならないように)
                    _context.Blit(current, target);
                }
            }
            foreach (var temp in _effectTemps) temp.InUse = false;
            _effectTemps.Clear();
            if (currentTemp != null) currentTemp.InUse = false;   // 読み終わった (GPU は命令の順に描くので、後の描画で使い回してよい)
            current = target;
            currentTemp = targetTemp;
        }
        return current;
    }

    /// <summary>v2.6 : トーンマップの前に絵を作る Uber のエフェクト (Bloom / Lens Flare) があるか</summary>
    internal bool HasUberPasses
    {
        get
        {
            if (!_enabled) return false;
            foreach (var slot in _slots) if (slot.Active && slot.Effect is IUberPostEffect { HasUberPass: true }) return true;
            return false;
        }
    }

    /// <summary>v2.6 : Uber のエフェクトの絵を作る (hdr = トーンマップが読む HDR)。借りた絵は EndCamera まで返さない</summary>
    internal void RunUber(RenderCommandBuffer cmd, RenderTexture hdr, RenderTexture? normal)
    {
        if (!HasUberPasses) return;
        using var pass = cmd.BeginPass("Post Process (Uber)");
        foreach (var slot in _byPoint[(int)PostEffectPoint.BeforeTonemap])
        {
            if (!slot.Active || slot.Effect is not IUberPostEffect { HasUberPass: true } uber) continue;
            _context.Begin(cmd, PostEffectPoint.BeforeTonemap, hdr, hdr, normal, true, _graphics!);
            using (cmd.BeginPass(slot.Definition.Name))
            {
                try { uber.RenderUber(_context, ref _uber, slot.Settings); }
                catch (Exception ex) { broken(slot, ex); }
            }
        }
        _effectTemps.Clear();   // 返さない (トーンマップが読む。EndCamera で返る)
    }

    /// <summary>v2.8 : Deferred の G-Buffer の金属・粗さ (SSR が読む。パイプラインが入れる。Forward は null)</summary>
    internal RenderTexture? MaterialTexture { get; set; }

    /// <summary>
    /// v2.8 : 差し込む所 point のエフェクトを、target (HDR) の上に直接描く。エフェクトごとに target の写しを Source にし、Destination = target
    /// (AfterOpaque。MSAA の HDR / 深度をそのまま半透明の描画に使い続けられる。エフェクトは重ねる描き方 (ブレンド) か全面を描く)
    /// </summary>
    internal void RunInPlace(RenderCommandBuffer cmd, PostEffectPoint point, RenderTexture target, RenderTexture? normal)
    {
        if (!HasActive(point)) return;
        using var pointPass = cmd.BeginPass(PointPassNames[(int)point]);
        foreach (var slot in _byPoint[(int)point])
        {
            if (!slot.Active || slot.Effect is IUberPostEffect) continue;
            var copy = acquire(RenderTextureFormat.RGBA16F, 1.0f);
            _context.Begin(cmd, point, copy.Texture, target, normal, true, _graphics!);
            using (cmd.BeginPass(slot.Definition.Name))
            {
                using (cmd.BeginPass("Copy HDR")) _context.Blit(target, copy.Texture);
                try { slot.Effect.RenderInternal(_context, slot.Settings); }
                catch (Exception ex) { broken(slot, ex); }
            }
            foreach (var temp in _effectTemps) temp.InUse = false;
            _effectTemps.Clear();
            copy.InUse = false;
        }
    }

    /// <summary>カメラを描き終わった : Run が返した一時的な絵も返す</summary>
    public void EndCamera()
    {
        foreach (var temp in _pool) temp.InUse = false;
        _effectTemps.Clear();
    }

    internal RenderTexture AcquireForEffect(RenderTextureFormat format, float scale)
    {
        var temp = acquire(format, scale);
        _effectTemps.Add(temp);
        return temp.Texture;
    }

    /// <summary>パイプラインが使う一時的な絵 (EndCamera で返る)</summary>
    internal RenderTexture AcquireTemporary(RenderTextureFormat format, float scale = 1.0f) => acquire(format, scale).Texture;

    private Temp acquire(RenderTextureFormat format, float scale)
    {
        scale = Math.Clamp(scale, 1.0f / 64.0f, 2.0f);
        var frame = Time.FrameCount;
        foreach (var temp in _pool)
        {
            if (temp.InUse || temp.Format != format || temp.Scale != scale) continue;
            temp.InUse = true;
            temp.LastUsed = frame;
            return temp;
        }
        var name = $"PostFX {format} x{scale:0.###} #{_tempSerial++}";
        var created = new Temp { Texture = RenderTexture.Create(format, scale, name: name), Format = format, Scale = scale, InUse = true, LastUsed = frame };
        _pool.Add(created);
        return created;
    }

    public void Dispose()
    {
        for (int i = _slots.Count - 1; i >= 0; i--) removeSlot(i);
        foreach (var temp in _pool) temp.Texture.Dispose();
        _pool.Clear();
    }
}

/// <summary>v2.5 : カメラに効くプロファイルと重み (カメラの物が先、Volume は Priority の順。RenderSettingsSystem が作る)</summary>
internal sealed class PostProcessLayers
{
    private readonly List<(PostProcessProfile Profile, float Weight)> _items = new();
    public int Count => _items.Count;
    public (PostProcessProfile Profile, float Weight) this[int index] => _items[index];
    public void Clear() => _items.Clear();
    public void Add(PostProcessProfile profile, float weight) => _items.Add((profile, weight));
    public bool Enabled = true;   // カメラの PostProcessing
}

/// <summary>v2.5 : トーンマップと 1 回で描く軽いエフェクトの値 (Vignette / Chromatic Aberration)</summary>
internal struct UberValues
{
    // v2.6 : Bloom / Lens Flare の絵 (RunUber が入れる)
    public RenderTexture? Bloom;
    public RenderTexture? BloomQuarter;   // Bloom の 1/4 の段 (Lens Flare が使う。しきい値を通した明るい所)
    public float   BloomIntensity;
    public Vector3 BloomTint;
    public RenderTexture? Dirt;
    public float   DirtIntensity;
    public RenderTexture? Flare;
    public float   FlareIntensity;
    public float   ChromaticAberration;
    public float   VignetteIntensity;
    public Vector3 VignetteColor;
    public float   VignetteSmoothness;
    public Vector2 VignetteCenter;
    public float   VignetteRoundness;
    public bool    VignetteRounded;

    public readonly bool Any => ChromaticAberration > 0.0f || VignetteIntensity > 0.0f || Bloom != null || Flare != null;
}
