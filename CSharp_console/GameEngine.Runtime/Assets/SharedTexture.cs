using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// マテリアルのテクスチャの共有 (v8.4)
//   同じファイルを使うマテリアル (と実行時の写し) は、GPU のテクスチャを 1 枚だけ持つ。最後の 1 つが返した時に解放する
//   ファイルが変わった時は Forget : 次の Acquire は読み直す (古い物は、使っているマテリアルが返すまで残る)
// ==========================================================================
internal sealed class SharedTexture
{
    private static readonly Dictionary<string, SharedTexture> _loaded = new(StringComparer.OrdinalIgnoreCase);

    public uint Handle { get; }
    private readonly string _key;
    private int _users = 1;

    private SharedTexture(string key, uint handle) { _key = key; Handle = handle; }

    /// <summary>共有しているテクスチャの数 (確認用)</summary>
    public static int Count => _loaded.Count;

    /// <summary>読む (読んであれば同じ物)。使い終わったら Release。読めなければ null</summary>
    public static SharedTexture? Acquire(string file)
    {
        var key = Path.GetFullPath(file);
        if (_loaded.TryGetValue(key, out var shared)) { shared._users++; return shared; }
        var handle = NativeMethods.Renderer_LoadTexture(file);
        return handle == 0 ? null : _loaded[key] = new SharedTexture(key, handle);
    }

    /// <summary>v8.5 : 別のスレッドでデコードした物 (Renderer_DecodeTexture) を GPU に登録する。もう読んであれば、それを使う (decoded は返す)。使い終わったら Release</summary>
    public static SharedTexture? Adopt(string file, IntPtr decoded)
    {
        var key = Path.GetFullPath(file);
        if (_loaded.TryGetValue(key, out var shared))
        {
            NativeMethods.Renderer_ReleaseDecodedTexture(decoded);
            shared._users++;
            return shared;
        }
        var handle = NativeMethods.Renderer_CreateDecodedTexture(decoded);
        return handle == 0 ? null : _loaded[key] = new SharedTexture(key, handle);
    }

    /// <summary>v8.5 : 読んであるファイルの写し (メインのスレッドで取る)</summary>
    public static HashSet<string> LoadedFiles() => new(_loaded.Keys, StringComparer.OrdinalIgnoreCase);

    public void Release()
    {
        if (--_users > 0) return;
        if (_loaded.TryGetValue(_key, out var shared) && shared == this) _loaded.Remove(_key);
        NativeMethods.Renderer_ReleaseTexture(Handle);
    }

    public static void Forget(string file) => _loaded.Remove(Path.GetFullPath(file));
}
