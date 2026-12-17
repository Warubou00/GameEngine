using System.Numerics;
using System.Text.Json;
using GameEngine.Fbx;

// ==========================================================================
// BA1 : Blender アドオンが書いた .mod.fbx / .skl.fbx / .anm.fbx をエンジンの読み込みで読み、曲げた頂点の位置を確かめる
//   頂点の位置 = Σ 重み × (部品の点 × 逆バインド行列 × 骨の世界の行列(時間))   (骨の世界はスケルトンの根から。エンジンの SkinningSystem と同じ)
//   骨の値 : アニメーションに列があればその時間の値 (刻みの間は直線 / 球面線形)、無ければスケルトンの休みの姿勢
//
//   FbxCheck expect <dir> <base> <anm file> <expected.json>
//       Blender が書いた期待値 (メッシュの名前 → フレーム → 頂点ごとの世界の位置 (エンジンの空間)) と比べる
//   FbxCheck compare <dirA> <baseA> <anmA> <dirB> <baseB> <anmB> <seconds...>
//       2 組 (元の FBX と Blender で書き直した物など) を同じ時間で比べる (部品の名前と頂点の番号で合わせる)
//   FbxCheck textures <mod.fbx> <expected.json>   (TX)
//       エンジンの読み込みでマテリアルの色のテクスチャを探す。expected.json = { "マテリアル名": { "file": "名前" | null, "embedded": bool } }
//       あわせて FBX の全部のテクスチャ (法線など) が見つかる (または入っている) ことを確かめる
//   FbxCheck parts <mod.fbx> <expected.json>   (TS3)
//       Toon Parts : expected.json = { "parts": { "マテリアル名": { "triangles": 数, "alpha": 頂点の色の A } } }
//       マテリアルの名前 / サブメッシュごとの三角形の数 / そのサブメッシュの頂点の色の A (1/255 の差まで) を確かめる
//   FbxCheck lod <mod.fbx> <expected.json>   (ST2)
//       Mesh LOD : expected.json = { "nodes": { "名前": [LOD0 の三角形, LOD1, ...] }, "whole": [まるごとの LOD ごと], "placed": [Place by Nodes の名前] }
//       エンジンの読み込みの計画 (ModelLods.MakePlan) で #名前 / まるごとの各 LOD を読み、三角形の数とマテリアルを確かめる
//   終了コード 0 = 全部合った
// ==========================================================================

static class Program
{
    const float Tolerance = 1e-3f;   // 1 mm
    static int _fail, _pass;

    static int Main(string[] args)
    {
        try
        {
            switch (args.FirstOrDefault())
            {
                case "expect": Expect(args[1], args[2], args[3], args[4]); break;
                case "textures": Textures(args[1], args[2]); break;
                case "parts": Parts(args[1], args[2]); break;
                case "lod": Lod(args[1], args[2]); break;
                case "compare": Compare(args[1], args[2], args[3], args[4], args[5], args[6], args.Skip(7).Select(float.Parse).ToArray()); break;
                default: Console.WriteLine("usage: FbxCheck expect <dir> <base> <anm> <expected.json> | textures <mod.fbx> <expected.json> | parts <mod.fbx> <expected.json> | compare <dirA> <baseA> <anmA> <dirB> <baseB> <anmB> <seconds...>"); return 2;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL : {ex.GetType().Name} : {ex.Message}");
            _fail++;
        }
        Console.WriteLine($"FbxCheck : {_pass} pass / {_fail} fail");
        return _fail == 0 ? 0 : 1;
    }

    static void Check(bool ok, string what)
    {
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} : {what}");
    }

    // ---------------------------------------------------------------------
    // 読む
    // ---------------------------------------------------------------------

    sealed class Character
    {
        public required FbxAsset Model, Skeleton, Animation;
        public required List<FbxSkeletonBone> Bones;
        public required FbxAnimationData Clip;
        public required Dictionary<string, FbxModelData> Parts;   // スキンのある部品 (ノードの名前 → 形)
    }

    static FbxAsset Load(string file)
    {
        var asset = FbxAsset.Load(file, file);
        Check(asset.IsValid, $"{Path.GetFileName(file)} loads ({asset.Error ?? string.Join(", ", asset.Summary.Select(s => $"{s.Label} {s.Value}"))})");
        foreach (var w in asset.Warnings) Console.WriteLine($"       warning : {w}");
        if (!asset.IsValid || asset.Scene == null) throw new InvalidDataException($"{file} : {asset.Error}");
        return asset;
    }

    static Character Read(string dir, string baseName, string anm)
    {
        var mod = Path.Combine(dir, baseName + FbxAsset.ModelExtension);
        var model = Load(mod);
        var skeleton = Load(Path.Combine(dir, baseName + FbxAsset.SkeletonExtension));
        var animation = Load(Path.Combine(dir, anm));
        var bones = FbxAnimationImporter.ImportSkeleton(skeleton.Scene!);
        var clip = FbxAnimationImporter.ImportAnimation(animation.Scene!);
        foreach (var w in clip.Warnings) Console.WriteLine($"       warning : {w}");
        Console.WriteLine($"       skeleton : {bones.Count} bones ({string.Join(", ", bones.Take(8).Select(b => b.Name))}{(bones.Count > 8 ? ", ..." : "")})");
        Console.WriteLine($"       clip '{clip.Name}' : {clip.FrameRate} fps, {clip.Duration:F3} s, {clip.FrameCount} frames, {clip.Tracks.Count} tracks");
        var parts = new Dictionary<string, FbxModelData>(StringComparer.Ordinal);
        foreach (var geometry in model.Scene!.OfKind("Geometry", "Mesh"))
        {
            var node = geometry.Parents.Select(p => p.Parent).FirstOrDefault(p => p.Kind == "Model");
            if (node == null || parts.ContainsKey(node.Name)) continue;
            var data = FbxModelImporter.Import(model.Scene!, mod, null, null, node.Name);
            foreach (var w in data.Warnings) Console.WriteLine($"       warning : {node.Name} : {w}");
            if (data.HasSkin) parts[node.Name] = data;
            Console.WriteLine($"       part '{node.Name}' : {data.Positions.Count} vertices, {data.TriangleCount} triangles, {data.SkinBones.Count} skin bones");
        }
        return new Character { Model = model, Skeleton = skeleton, Animation = animation, Bones = bones, Clip = clip, Parts = parts };
    }

    // ---------------------------------------------------------------------
    // 姿勢
    // ---------------------------------------------------------------------

    static Matrix4x4[] BoneWorlds(Character c, float? seconds)
    {
        var tracks = c.Clip.Tracks.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var world = new Matrix4x4[c.Bones.Count];
        for (int i = 0; i < c.Bones.Count; i++)
        {
            var b = c.Bones[i];
            Vector3 p = b.Position, s = b.Scale;
            var r = b.Rotation;
            if (seconds is { } time && tracks.TryGetValue(b.Name, out var t))
            {
                var frame = Math.Clamp(time, 0, c.Clip.Duration) * c.Clip.FrameRate;
                var f0 = Math.Clamp((int)MathF.Floor(frame), 0, c.Clip.FrameCount - 1);
                var f1 = Math.Min(f0 + 1, c.Clip.FrameCount - 1);
                var a = Math.Clamp(frame - f0, 0, 1);
                p = Vector3.Lerp(t.Positions[f0], t.Positions[f1], a);
                r = Quaternion.Slerp(t.Rotations[f0], t.Rotations[f1], a);
                s = Vector3.Lerp(t.Scales[f0], t.Scales[f1], a);
            }
            var local = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(p);
            world[i] = b.Parent >= 0 ? local * world[b.Parent] : local;
        }
        return world;
    }

    /// <summary>部品の名前 → 頂点の番号 (FBX の点の番号) → 世界の位置。seconds = null なら休みの姿勢</summary>
    static Dictionary<string, Dictionary<int, Vector3>> Pose(Character c, float? seconds)
    {
        var world = BoneWorlds(c, seconds);
        var boneIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < c.Bones.Count; i++) boneIndex.TryAdd(c.Bones[i].Name, i);
        var result = new Dictionary<string, Dictionary<int, Vector3>>(StringComparer.Ordinal);
        foreach (var (name, data) in c.Parts)
        {
            var points = result[name] = new Dictionary<int, Vector3>();
            for (int v = 0; v < data.Positions.Count; v++)
            {
                var (i0, i1, i2, i3) = data.SkinIndices[v];
                var w = data.SkinWeights[v];
                var sum = Vector3.Zero;
                foreach (var (k, weight) in new[] { (i0, w.X), (i1, w.Y), (i2, w.Z), (i3, w.W) })
                {
                    if (weight <= 0) continue;
                    if (k >= data.SkinBones.Count || !boneIndex.TryGetValue(data.SkinBones[k], out var bi))
                        throw new InvalidDataException($"{name} : vertex {v} uses a bone that is not in the skeleton ({(k < data.SkinBones.Count ? data.SkinBones[k] : "still bone")})");
                    sum += weight * Vector3.Transform(Vector3.Transform(data.Positions[v], data.SkinInverseBind[k]), world[bi]);
                }
                points[data.Sources[v].ControlPoint] = sum;
            }
        }
        return result;
    }

    static void ComparePose(string label, Dictionary<string, Dictionary<int, Vector3>> actual, Func<string, int, Vector3?> expected)
    {
        foreach (var (part, points) in actual)
        {
            float max = 0; int worst = -1, missing = 0;
            foreach (var (cp, p) in points)
            {
                if (expected(part, cp) is not { } e) { missing++; continue; }
                var d = Vector3.Distance(p, e);
                if (d > max) { max = d; worst = cp; }
            }
            Check(missing == 0 && max <= Tolerance, $"{label} '{part}' : {points.Count} points, max error {max * 1000:F3} mm (point {worst}){(missing > 0 ? $", {missing} not found" : "")}");
        }
    }

    // ---------------------------------------------------------------------
    // expect : Blender の期待値と比べる
    // ---------------------------------------------------------------------

    static void Expect(string dir, string baseName, string anm, string expectedJson)
    {
        var c = Read(dir, baseName, anm);
        using var doc = JsonDocument.Parse(File.ReadAllText(expectedJson));
        var root = doc.RootElement;
        // 骨と時間
        var expectedBones = root.GetProperty("bones").EnumerateArray().Select(e => e.GetString()!).ToList();
        var names = c.Bones.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        Check(expectedBones.All(names.Contains), $"skeleton has the bones {string.Join(", ", expectedBones)}");
        Check(!c.Bones.Any(b => b.Name.EndsWith("_end", StringComparison.Ordinal)), "no leaf bones (xxx_end)");
        if (root.TryGetProperty("clip", out var clipName))   // BA2 : FBX のクリップの名前 = クリップ名 (以前はシーンの名前 "Scene")
            Check(c.Clip.Name == clipName.GetString(), $"clip name '{c.Clip.Name}' = '{clipName.GetString()}'");
        var fps = root.GetProperty("fps").GetSingle();
        var frames = root.GetProperty("frames");
        Check(Math.Abs(c.Clip.FrameRate - fps) < 1e-3, $"clip fps {c.Clip.FrameRate} = {fps}");
        var expectedDuration = root.GetProperty("duration").GetSingle();
        Check(Math.Abs(c.Clip.Duration - expectedDuration) < 1e-3, $"clip duration {c.Clip.Duration:F4} = {expectedDuration:F4}");
        Check(c.Parts.Count == root.GetProperty("meshes").EnumerateObject().Count(), $"{c.Parts.Count} skinned parts");
        // 休みの姿勢
        var meshes = root.GetProperty("meshes");
        Vector3? lookup(string pose, string part, int cp)
        {
            if (!meshes.TryGetProperty(part, out var m) || !m.TryGetProperty(pose, out var list) || cp >= list.GetArrayLength()) return null;
            var e = list[cp];
            return new Vector3(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
        }
        ComparePose("rest", Pose(c, null), (p, cp) => lookup("rest", p, cp));
        foreach (var f in frames.EnumerateArray())
        {
            var key = f.GetProperty("key").GetString()!;
            var seconds = f.GetProperty("seconds").GetSingle();
            ComparePose($"t={seconds:F3}s", Pose(c, seconds), (p, cp) => lookup(key, p, cp));
        }
    }

    // ---------------------------------------------------------------------
    // compare : 2 組を比べる
    // ---------------------------------------------------------------------

    static void Compare(string dirA, string baseA, string anmA, string dirB, string baseB, string anmB, float[] seconds)
    {
        Console.WriteLine($"--- A : {dirA}");
        var a = Read(dirA, baseA, anmA);
        Console.WriteLine($"--- B : {dirB}");
        var b = Read(dirB, baseB, anmB);
        var bonesA = a.Bones.Where(x => x.IsBone).Select(x => x.Name).ToList();
        var bonesB = b.Bones.Where(x => x.IsBone).Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        Check(bonesA.All(bonesB.Contains), $"B has all {bonesA.Count} bones of A");
        // BA3 : fps の違うシーンに読んだ物は fps が違ってよい (長さの秒が同じなら。比べる時間は両方の刻みに乗る時間にする)
        Check(Math.Abs(a.Clip.Duration - b.Clip.Duration) < 1e-3,
            $"clip A {a.Clip.Duration:F3} s @ {a.Clip.FrameRate} / B {b.Clip.Duration:F3} s @ {b.Clip.FrameRate}");
        Check(a.Parts.Keys.All(b.Parts.ContainsKey), $"B has the skinned parts of A ({string.Join(", ", a.Parts.Keys)})");
        // 骨の休みの姿勢の位置 (世界)
        var worldA = BoneWorlds(a, null);
        var worldB = BoneWorlds(b, null);
        var indexB = b.Bones.Select((x, i) => (x.Name, i)).GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().i);
        float maxBone = 0; string worstBone = "";
        for (int i = 0; i < a.Bones.Count; i++)
        {
            if (!a.Bones[i].IsBone || !indexB.TryGetValue(a.Bones[i].Name, out var j)) continue;
            var d = Vector3.Distance(worldA[i].Translation, worldB[j].Translation);
            if (d > maxBone) { maxBone = d; worstBone = a.Bones[i].Name; }
        }
        Check(maxBone <= Tolerance, $"rest bone positions : max error {maxBone * 1000:F3} mm ({worstBone})");
        foreach (var t in new float?[] { null }.Concat(seconds.Select(s => (float?)s)))
        {
            // 骨の位置 (世界) : ずれた時にどの骨からかが分かるように
            var wa = BoneWorlds(a, t);
            var wb = BoneWorlds(b, t);
            float maxT = 0; string worstT = "";
            for (int i = 0; i < a.Bones.Count; i++)
            {
                if (!indexB.TryGetValue(a.Bones[i].Name, out var j)) continue;
                var d = Vector3.Distance(wa[i].Translation, wb[j].Translation);
                if (d > maxT) { maxT = d; worstT = a.Bones[i].Name; }
                if (d > Tolerance && i < 3) Console.WriteLine($"       {a.Bones[i].Name} : A {wa[i].Translation} / B {wb[j].Translation}");
            }
            Check(maxT <= Tolerance, $"{(t is { } u ? $"t={u:F3}s" : "rest")} bone positions : max error {maxT * 1000:F3} mm ({worstT})");
            var pb = Pose(b, t);
            ComparePose(t is { } s ? $"t={s:F3}s" : "rest", Pose(a, t), (part, cp) => pb.TryGetValue(part, out var m) && m.TryGetValue(cp, out var v) ? v : null);
        }
    }

    // ---------------------------------------------------------------------
    // TX : テクスチャ
    // ---------------------------------------------------------------------
    static void Textures(string modFile, string expectedJson)
    {
        var asset = Load(modFile);
        var embedded = Path.Combine(Path.GetTempPath(), "FbxCheckTextures");
        var data = FbxModelImporter.Import(asset.Scene!, modFile, null, embedded);
        var expected = JsonDocument.Parse(File.ReadAllText(expectedJson)).RootElement;
        foreach (var e in expected.EnumerateObject())
        {
            var m = data.Materials.FirstOrDefault(x => x.Name == e.Name);
            Check(m != null, $"material '{e.Name}' is in the FBX");
            if (m == null) continue;
            var file = e.Value.GetProperty("file");
            if (file.ValueKind == JsonValueKind.Null)
            {
                Check(m.TexturePath == null, $"'{e.Name}' : no color texture (got {m.TexturePath ?? "none"})");
                continue;
            }
            Check(m.TexturePath != null && File.Exists(m.TexturePath), $"'{e.Name}' : color texture found ({m.TextureName} → {m.TexturePath ?? "not found"})");
            Check(string.Equals(m.TextureName, file.GetString(), StringComparison.OrdinalIgnoreCase), $"'{e.Name}' : texture name {m.TextureName} == {file.GetString()}");
            var wantEmbedded = e.Value.GetProperty("embedded").GetBoolean();
            Check(m.TextureEmbedded == wantEmbedded, $"'{e.Name}' : embedded {m.TextureEmbedded} == {wantEmbedded}");
            if (!wantEmbedded && m.TexturePath != null)
                Check(Path.GetFullPath(m.TexturePath).StartsWith(Path.GetDirectoryName(Path.GetFullPath(modFile))!, StringComparison.OrdinalIgnoreCase),
                      $"'{e.Name}' : the texture is beside the FBX ({m.TexturePath})");
        }
        foreach (var (name, found, isEmbedded) in FbxModelImporter.TextureReferences(asset.Scene!, modFile))
            Check(isEmbedded || found != null, $"texture '{name}' : {(isEmbedded ? "in the FBX" : found ?? "NOT FOUND")}");
    }

    // ---------------------------------------------------------------------
    // TS3 : Toon Parts (部位ごとのサブメッシュと頂点の色の A)
    // ---------------------------------------------------------------------

    static void Parts(string modFile, string expectedJson)
    {
        var asset = Load(modFile);
        var data = FbxModelImporter.Import(asset.Scene!, modFile, null, Path.Combine(Path.GetTempPath(), "FbxCheckParts"));
        var expected = JsonDocument.Parse(File.ReadAllText(expectedJson)).RootElement.GetProperty("parts");
        Console.WriteLine($"  {data.Positions.Count} vertices, {data.TriangleCount} triangles, materials : {string.Join(", ", data.Materials.Select(m => m.Name))}");
        Check(data.Colors.Count == data.Positions.Count, $"every vertex has a color ({data.Colors.Count} / {data.Positions.Count})");
        var total = 0;
        foreach (var e in expected.EnumerateObject())
        {
            var mi = data.Materials.FindIndex(m => m.Name == e.Name);
            Check(mi >= 0, $"material '{e.Name}' is in the FBX");
            if (mi < 0) continue;
            var subs = data.SubMeshes.Where(s => s.Material == mi).ToList();
            var tris = subs.Sum(s => s.IndexCount / 3);
            total += tris;
            var want = e.Value.GetProperty("triangles").GetInt32();
            Check(tris == want, $"'{e.Name}' : {tris} triangles == {want}");
            var alpha = e.Value.GetProperty("alpha").GetSingle();
            var verts = subs.SelectMany(s => Enumerable.Range(s.FirstIndex, s.IndexCount).Select(i => (int)data.Indices[i])).Distinct().ToList();
            var bad = verts.Count(v => MathF.Abs(data.Colors[v].W - alpha) > 1.5f / 255);
            var range = verts.Count > 0 ? $"{verts.Min(v => data.Colors[v].W):F3}..{verts.Max(v => data.Colors[v].W):F3}" : "-";
            Check(bad == 0, $"'{e.Name}' : vertex color A = {alpha:F3} on all {verts.Count} vertices (got {range}, {bad} differ)");
        }
        Check(total == data.TriangleCount, $"the parts hold all triangles ({total} / {data.TriangleCount})");
    }

    // ST2 : Mesh LOD
    static void Lod(string modFile, string expectedJson)
    {
        var asset = Load(modFile);
        var scene = asset.Scene!;
        var temp = Path.Combine(Path.GetTempPath(), "FbxCheckLod");
        var expected = JsonDocument.Parse(File.ReadAllText(expectedJson)).RootElement;
        Console.WriteLine($"  nodes : {string.Join(", ", GameEngine.ModelLods.MeshNodes(scene))}");
        var levels = expected.TryGetProperty("levels", out var lv) ? lv.GetInt32() : 2;   // ST4 : stage_synthetic も同じ形
        Check(GameEngine.ModelLods.LevelCount(scene) == levels, $"LOD levels in the FBX = {GameEngine.ModelLods.LevelCount(scene)} ({levels})");
        foreach (var e in expected.GetProperty("nodes").EnumerateObject())
        {
            var want = e.Value.EnumerateArray().Select(v => v.GetInt32()).ToArray();
            var plan = GameEngine.ModelLods.MakePlan(scene, e.Name);
            Check(plan.BaseNode == e.Name + "_LOD0", $"#{e.Name} : the body is {plan.BaseNode}");
            Check(plan.Levels.Count == want.Length - 1, $"#{e.Name} : {plan.Levels.Count} lower LODs ({want.Length - 1})");
            var body = FbxModelImporter.Import(scene, modFile, null, temp, plan.BaseNode);
            Check(body.TriangleCount == want[0], $"#{e.Name} LOD0 : {body.TriangleCount} triangles == {want[0]}");
            var bodyMaterials = body.SubMeshes.Select(s => body.Materials[s.Material].Name).ToHashSet();
            for (int k = 0; k < plan.Levels.Count && k + 1 < want.Length; k++)
            {
                var lod = FbxModelImporter.Import(scene, modFile, null, temp, plan.Levels[k].Node, plan.Levels[k].Filter);
                Check(lod.TriangleCount == want[k + 1], $"#{e.Name} LOD{k + 1} ({plan.Levels[k].Node}) : {lod.TriangleCount} triangles == {want[k + 1]}");
                var materials = lod.SubMeshes.Select(s => lod.Materials[s.Material].Name).ToHashSet();
                Check(materials.SetEquals(bodyMaterials), $"#{e.Name} LOD{k + 1} : materials {string.Join(", ", materials)} == LOD0");
                var size0 = body.BoundsMax - body.BoundsMin;
                var size = lod.BoundsMax - lod.BoundsMin;
                Check(Vector3.Distance(size0, size) < size0.Length() * 0.1f && Vector3.Distance(body.BoundsMin, lod.BoundsMin) < size0.Length() * 0.1f,
                      $"#{e.Name} LOD{k + 1} : in the same place as LOD0 (bounds {lod.BoundsMin} .. {lod.BoundsMax})");
            }
            // #名前_LOD0 で置いても同じ LOD / #名前_LOD1 を直に置くと LOD は無い
            Check(GameEngine.ModelLods.MakePlan(scene, e.Name + "_LOD0").Levels.Count == want.Length - 1, $"#{e.Name}_LOD0 also has the LODs");
            Check(GameEngine.ModelLods.MakePlan(scene, e.Name + "_LOD1").Levels.Count == 0, $"#{e.Name}_LOD1 alone has no LOD");
        }
        var whole = expected.GetProperty("whole").EnumerateArray().Select(v => v.GetInt32()).ToArray();
        var all = GameEngine.ModelLods.MakePlan(scene, null);
        var wholeBody = FbxModelImporter.Import(scene, modFile, null, temp, null, all.BaseFilter);
        Check(wholeBody.TriangleCount == whole[0], $"whole LOD0 : {wholeBody.TriangleCount} triangles == {whole[0]}");
        for (int k = 0; k < all.Levels.Count && k + 1 < whole.Length; k++)
        {
            var lod = FbxModelImporter.Import(scene, modFile, null, temp, null, all.Levels[k].Filter);
            Check(lod.TriangleCount == whole[k + 1], $"whole LOD{k + 1} : {lod.TriangleCount} triangles == {whole[k + 1]}");
        }
        var placed = GameEngine.ModelLods.MeshNodes(scene).Where(n => !GameEngine.ModelLods.IsLowerLod(n))
            .Select(n => GameEngine.ModelLods.Split(n) is var s && s.Level == 0 ? s.Base : n).OrderBy(n => n).ToArray();
        var wantPlaced = expected.GetProperty("placed").EnumerateArray().Select(v => v.GetString()!).OrderBy(n => n).ToArray();
        Check(placed.SequenceEqual(wantPlaced), $"Place by Nodes makes {string.Join(", ", placed)}");
    }
}
