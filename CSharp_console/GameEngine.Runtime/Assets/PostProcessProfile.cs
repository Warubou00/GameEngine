using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameEngine.Rendering;

// ==========================================================================
// v2.5 : ポストプロセスのプロファイル (Assets の「名前.postprocess.json」。Unity の Volume Profile / UE の Post Process Settings)
//   「どのエフェクトを、どの値で」の一覧。カメラ (Camera.PostProcessProfile) か Volume (Volume.Profile) に付けて使う
//   {
//     "format": "GameEnginePostProcessProfile", "version": 1,
//     "effects": [
//       { "type": "Vignette", "enabled": true, "overrides": { "Intensity": 0.4, "Color": [0, 0, 0] } },
//       { "type": "Shader", "shader": "Assets/Shaders/Underwater.posteffect.hlsl", "enabled": true, "overrides": { "Distortion": 0.2 } }
//     ]
//   }
//   overrides に書いた項目だけを「上書き」する (書いていない項目は、混ぜる前の値のまま)
//   知らないエフェクト / 項目 (スクリプトを消した時など) も消さずに残す (保存し直しても値がなくならない)
// ==========================================================================
public sealed class PostProcessProfile
{
    public const string FormatName = "GameEnginePostProcessProfile";
    public const string Extension  = ".postprocess.json";

    /// <summary>アセットのパス (Assets/...)。コードで作った物は空</summary>
    public string Path { get; set; } = "";

    /// <summary>中身が変わった回数 (読み直し / エディターの編集。混ぜた値の作り直しに使う)</summary>
    public int Version { get; private set; }

    public List<PostProcessProfileEffect> Effects { get; } = new();

    public PostProcessProfile()
    {
    }

    /// <summary>中身を変えた後に呼ぶ (コードやエディターで Effects / Overrides を書き換えた時)</summary>
    public void MarkChanged() => Version++;

    /// <summary>名前 (type) のエフェクトを探す (シェーダーのエフェクトは shader のパスでも)</summary>
    public PostProcessProfileEffect? Find(string type, string? shader = null)
    {
        foreach (var effect in Effects)
        {
            if (shader != null ? string.Equals(effect.Shader, shader, StringComparison.OrdinalIgnoreCase) : effect.Type == type) return effect;
        }
        return null;
    }

    /// <summary>エフェクトを足す (同じ物があればそれを返す)</summary>
    public PostProcessProfileEffect Add(string type, string? shader = null)
    {
        if (Find(type, shader) is { } found) return found;
        var effect = new PostProcessProfileEffect { Type = type, Shader = shader };
        Effects.Add(effect);
        MarkChanged();
        return effect;
    }

    // ---------------------------------------------------------------------
    // JSON
    // ---------------------------------------------------------------------

    public static PostProcessProfile FromJson(string json, string path = "")
    {
        var profile = new PostProcessProfile { Path = path };
        profile.SetJson(json);
        return profile;
    }

    /// <summary>中身を差し替える (同じインスタンスのまま。読み直し)</summary>
    public void SetJson(string json)
    {
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                   ?? throw new InvalidDataException("A post process profile must be a JSON object.");
        if (root["format"]?.GetValue<string>() is { } format && format != FormatName) throw new InvalidDataException($"Not a post process profile ({format}).");
        var list = new List<PostProcessProfileEffect>();
        if (root["effects"] is JsonArray effects)
        {
            foreach (var node in effects)
            {
                if (node is not JsonObject e) continue;
                var effect = new PostProcessProfileEffect
                {
                    Type    = e["type"]?.GetValue<string>() ?? "",
                    Shader  = e["shader"]?.GetValue<string>(),
                    Enabled = e["enabled"]?.GetValue<bool>() ?? true,
                };
                if (e["overrides"] is JsonObject overrides)
                {
                    foreach (var (name, value) in overrides)
                    {
                        if (value != null) effect.Overrides[name] = value.DeepClone();
                    }
                }
                list.Add(effect);
            }
        }
        Effects.Clear();
        Effects.AddRange(list);
        MarkChanged();
    }

    public string ToJson()
    {
        var effects = new JsonArray();
        foreach (var effect in Effects)
        {
            var e = new JsonObject { ["type"] = effect.Type };
            if (!string.IsNullOrEmpty(effect.Shader)) e["shader"] = effect.Shader;
            e["enabled"] = effect.Enabled;
            var overrides = new JsonObject();
            foreach (var (name, value) in effect.Overrides.OrderBy(p => p.Key, StringComparer.Ordinal)) overrides[name] = value.DeepClone();
            e["overrides"] = overrides;
            effects.Add(e);
        }
        var root = new JsonObject { ["format"] = FormatName, ["version"] = 1, ["effects"] = effects };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}

/// <summary>プロファイルの中の 1 つのエフェクト</summary>
public sealed class PostProcessProfileEffect
{
    /// <summary>エフェクトの名前 ([PostEffect] の Name)。シェーダーだけのエフェクトは "Shader"</summary>
    public string Type { get; set; } = "";
    /// <summary>シェーダーだけのエフェクト (.posteffect.hlsl) のパス。それ以外は null</summary>
    public string? Shader { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>上書きする項目 (フィールドの名前 → 値。数 / 真偽 / 文字列 / 数の配列)</summary>
    public Dictionary<string, JsonNode> Overrides { get; } = new(StringComparer.Ordinal);

    /// <summary>表示とエフェクトを探すのに使う名前 (シェーダーのエフェクトは "Shader:パス")</summary>
    public string Key => Shader is { Length: > 0 } shader ? PostEffectDefinition.ShaderKey(shader) : Type;

    // 混ぜる時の控え (PostProcessStack。プロファイルの Version と定義が変わった時だけ作り直す)
    internal int ResolvedVersion = -1;
    internal PostEffectDefinition? ResolvedDefinition;
    internal float[]?   ResolvedValues;
    internal string?[]? ResolvedStrings;
    internal bool[]?    ResolvedMask;   // フィールドごとの「上書きする」
    internal int        ResolvedLayoutVersion;

    /// <summary>項目を上書きにして値を入れる (float / int / bool / enum / string / Vector2〜4)</summary>
    public void SetOverride(string field, object value) => Overrides[field] = SettingsLayout.ToJson(value);

    /// <summary>上書きをやめる (混ぜる前の値になる)</summary>
    public bool ClearOverride(string field) => Overrides.Remove(field);
}
