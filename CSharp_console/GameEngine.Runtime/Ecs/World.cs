namespace GameEngine;

// ForEach に渡す処理 (コンポーネントは ref で受け取るので、その場で書き換えられる)
public delegate void ForEachAction<T1>(Entity entity, ref T1 c1);
public delegate void ForEachAction<T1, T2>(Entity entity, ref T1 c1, ref T2 c2);
public delegate void ForEachAction<T1, T2, T3>(Entity entity, ref T1 c1, ref T2 c2, ref T3 c3);

// ==========================================================================
// ECS の世界 (エンティティと、型ごとのコンポーネントの入れ物を持つ)
//
//   var e = world.CreateEntity();
//   world.Add(e, new Transform { Position = new Vector3(0, 1, 0) });
//   world.Add(e, new MeshRenderer(model));
//   world.ForEach((Entity e, ref Transform t, ref Spin s) => t.Rotation *= ...);
//
//   ※ForEach の中でエンティティ / コンポーネントを追加・削除しないこと (配列の順番が変わるため)
//     必要なら一度リストに集めて、ForEach の後で行う
// ==========================================================================
public sealed partial class World
{
    private int[]      _versions = new int[256];   // 番号ごとの世代 (生きている間の値)
    private bool[]     _alive    = new bool[256];
    private bool[]     _inactive = new bool[256];   // 無効 (自分か親の EntityInfo.Active が false。ED2)
    private int        _nextId;
    private readonly Stack<int> _freeIds = new();

    private readonly Dictionary<Type, IComponentPool> _pools    = new();
    private readonly List<IComponentPool>             _poolList = new();

    public int EntityCount { get; private set; }

    // ---------------------------------------------------------------------
    // エンティティ
    // ---------------------------------------------------------------------

    public Entity CreateEntity()
    {
        int id;
        if (_freeIds.Count > 0)
        {
            id = _freeIds.Pop();
        }
        else
        {
            id = _nextId++;
            if (id >= _versions.Length)
            {
                Array.Resize(ref _versions, _versions.Length * 2);
                Array.Resize(ref _alive,    _alive.Length * 2);
                Array.Resize(ref _inactive, _inactive.Length * 2);
            }
        }

        _versions[id]++;          // 使い回した番号は世代が上がる (古い Entity は IsAlive = false になる)
        _alive[id] = true;
        _inactive[id] = false;
        EntityCount++;
        return new Entity(id, _versions[id]);
    }

    // 名前を付けて作る (EntityInfo が付く。保存しても変わらない Id も付く。ED1)
    public Entity CreateEntity(string name)
    {
        var entity = CreateEntity();
        Add(entity, new EntityInfo(name));
        return entity;
    }

    // 生きている全てのエンティティ (番号の順)
    public IEnumerable<Entity> Entities
    {
        get
        {
            for (int id = 0; id < _nextId; id++)
            {
                if (_alive[id]) yield return new Entity(id, _versions[id]);
            }
        }
    }

    // 全ての型の入れ物 (保存 / エディター用)
    public IReadOnlyList<IComponentPool> Pools => _poolList;

    /// <summary>
    /// 型の入れ物を捨てる (ED7 : ゲームの DLL を読み直す前に、古い DLL の型の物を外す)。中のコンポーネントも消える
    /// エンジンの型 (System が入れ物を覚えている物) には使わないこと
    /// </summary>
    public int RemovePools(Func<Type, bool> match)
    {
        var removed = 0;
        foreach (var pool in _poolList.Where(p => match(p.ComponentType)).ToList())
        {
            foreach (var entity in Entities.ToList()) pool.Remove(entity.Id);
            _pools.Remove(pool.ComponentType);
            _poolList.Remove(pool);
            removed++;
            _poolsVersion++;
        }
        return removed;
    }

    // 型を知らずに入れ物を取る (無ければ作る。保存 / エディター用)
    public IComponentPool GetPool(Type type)
    {
        if (_pools.TryGetValue(type, out var pool)) return pool;
        // 入れ物の型を作って直接作る (ED7)。以前は GetPool<T> を MakeGenericMethod で呼んでいたので、
        // World の型のリフレクションの覚えにゲームの型が残り、読み直した古いゲームの DLL が解放されなかった
        var created = (IComponentPool)Activator.CreateInstance(typeof(ComponentPool<>).MakeGenericType(type), nonPublic: true)!;
        _pools.Add(type, created);
        _poolList.Add(created);
        return created;
    }

    // 全てのエンティティを削除する (シーンを読み込み直す前など)
    public void Clear()
    {
        Clearing?.Invoke();
        // 後ろから消す (空いた番号は積み上げなので、次に作る物が 0 番から順に使う。
        //  以前は前から消していたので、読み直したシーンの番号が逆順になり、階層の並びが逆になった)
        var entities = Entities.ToList();
        for (int i = entities.Count - 1; i >= 0; i--) DestroyEntity(entities[i]);
        Array.Clear(_sceneFlags);
        _anySceneInactive = false;
        Cleared?.Invoke();   // v1.14 : SceneManager が持っているシーンの一覧を空にする
    }

    /// <summary>Clear で全部消えた後 (v1.14。SceneManager が受け取る)</summary>
    internal event Action? Cleared;
    /// <summary>Clear で消す前 (v8.4。SceneManager が、物の使っているマテリアルの写しを集める)</summary>
    internal event Action? Clearing;

    // ---------------------------------------------------------------------
    // シーンの印 (v1.14。EntityInfo.SceneId ごと。SceneManager が書く)
    //   Inactive : そのシーンが無効 (待機 / 親のシーンが無効)。中の物は自分の Active に関係なく無効になる
    //   NotMain  : 今のメインシーン (SceneManager.ActiveScene) でないシーンの物 (サブシーン / 足したシーン / 永続。メインシーンを保存する時に書かない)
    //   0 番 (どのシーンでもない物) はいつも有効
    // ---------------------------------------------------------------------
    internal const byte SceneInactive = 1, SceneNotMain = 2;
    private byte[] _sceneFlags = new byte[16];

    internal void SetSceneFlags(int sceneId, byte flags)
    {
        if (sceneId <= 0) return;
        if (sceneId >= _sceneFlags.Length) Array.Resize(ref _sceneFlags, Math.Max(sceneId + 1, _sceneFlags.Length * 2));
        _sceneFlags[sceneId] = flags;
        _anySceneInactive = Array.Exists(_sceneFlags, f => (f & SceneInactive) != 0);
    }

    // 無効なシーンが 1 つでもあるか (無ければ IsSelfActive は Active を見るだけ。TransformSystem が毎フレーム全部の物で呼ぶので)
    //   以前 (S1 の最初) は毎回シーンの印を引いていて、1 万個の TransformSystem が 3〜9 % 遅くなった
    private bool _anySceneInactive;
    internal bool AnySceneInactive => _anySceneInactive;

    internal byte SceneFlags(int sceneId) => (uint)sceneId < (uint)_sceneFlags.Length ? _sceneFlags[sceneId] : (byte)0;

    /// <summary>EntityInfo の Active とシーンの有効を合わせた「自分の」有効 (親は含まない)</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal bool IsSelfActive(in EntityInfo info) =>
        info.Active && (!_anySceneInactive || (uint)info.SceneId >= (uint)_sceneFlags.Length || (_sceneFlags[info.SceneId] & SceneInactive) == 0);

    // エンティティと、その全てのコンポーネントを削除する
    public void DestroyEntity(Entity entity)
    {
        if (!IsAlive(entity)) return;

        foreach (var pool in _poolList)
        {
            pool.Remove(entity.Id);
        }
        _alive[entity.Id] = false;
        _freeIds.Push(entity.Id);
        EntityCount--;
    }

    public bool IsAlive(Entity entity) =>
        !entity.IsNull && entity.Id < _nextId && _alive[entity.Id] && _versions[entity.Id] == entity.Version;

    // ---------------------------------------------------------------------
    // 有効 / 無効 (ED2。Unity の activeInHierarchy / SetActive と同じ)
    //   無効な物は、エンジンの System (描画 / 物理 / ライト / カメラ / 音 / パーティクル) も ForEach も飛ばす
    //   自分の EntityInfo.Active が false か、親 (Transform.Parent を辿る) のどれかが無効なら無効
    //   親から子への伝わりは TransformSystem が毎フレーム計算する (SetActive の自分の分はすぐ効く)
    // ---------------------------------------------------------------------

    /// <summary>有効か (自分と親が全部有効)。生きていなければ false</summary>
    public bool IsActive(Entity entity) => IsAlive(entity) && !_inactive[entity.Id];

    /// <summary>自分の有効 / 無効を変える (EntityInfo.Active。無ければ付ける)</summary>
    public void SetActive(Entity entity, bool active)
    {
        ThrowIfDead(entity);
        var infos = GetPool<EntityInfo>();
        if (!infos.Has(entity.Id)) infos.Add(entity, new EntityInfo($"Entity {entity.Id}") { Active = active });
        else infos.Get(entity.Id).Active = active;
        SetActiveInHierarchy(entity.Id, IsSelfActive(infos.Get(entity.Id)));   // v1.14 : 無効なシーンの物は有効にしない
    }

    // 有効 / 無効が変わった回数 (描画などが「作り直す物があるか」を見るのに使う)
    public int ActivityVersion { get; private set; }

    internal void SetActiveInHierarchy(int id, bool active)
    {
        if (_inactive[id] != active) return;   // 変わっていない
        _inactive[id] = !active;
        ActivityVersion++;
    }

    // ---------------------------------------------------------------------
    // コンポーネント
    // ---------------------------------------------------------------------

    // 型ごとの入れ物 (無ければ作る)。System が詰めた配列を直接回す時に使う
    //   v1.2 : 型ごとに最後に引いた入れ物を覚える (同じ World で入れ物が捨てられていなければ、辞書を引かない)。
    //          GetComponent / Has / Get を毎フレーム何千回も呼んでも速いように (以前は毎回 Dictionary<Type> を引いていた)
    public ComponentPool<T> GetPool<T>() where T : struct
    {
        var cached = PoolCache<T>.Entry;
        if (cached != null && ReferenceEquals(cached.World, this) && cached.Version == _poolsVersion) return cached.Pool;

        ComponentPool<T> result;
        if (_pools.TryGetValue(typeof(T), out var pool)) result = (ComponentPool<T>)pool;
        else
        {
            result = new ComponentPool<T>();
            _pools.Add(typeof(T), result);
            _poolList.Add(result);
        }
        PoolCache<T>.Entry = new PoolCacheEntry<T>(this, _poolsVersion, result);   // 1 つの物にまとめて入れ替える (別のスレッドでも組がずれない)
        return result;
    }

    // 型ごとの覚え (別の World を使うと入れ替わるだけで、間違った入れ物は返さない)
    private sealed record PoolCacheEntry<T>(World World, int Version, ComponentPool<T> Pool) where T : struct;
    private static class PoolCache<T> where T : struct { public static PoolCacheEntry<T>? Entry; }
    private int _poolsVersion;   // 入れ物を捨てた回数 (RemovePools)。覚えた入れ物が古くないか見る

    public void Add<T>(Entity entity, in T component) where T : struct
    {
        ThrowIfDead(entity);
        GetPool<T>().Add(entity, component);
    }

    // 持っていれば置き換え、無ければ追加する
    public void Set<T>(Entity entity, in T component) where T : struct
    {
        ThrowIfDead(entity);
        GetPool<T>().Set(entity, component);   // v1.18 : 置き換えた時に Replaced を呼ぶ (名前の索引のため)
    }

    public bool Has<T>(Entity entity) where T : struct => IsAlive(entity) && GetPool<T>().Has(entity.Id);

    // コンポーネントへの参照 (書き換えるとそのまま反映される)
    public ref T Get<T>(Entity entity) where T : struct
    {
        ThrowIfDead(entity);
        return ref GetPool<T>().Get(entity.Id);
    }

    public void Remove<T>(Entity entity) where T : struct
    {
        if (!IsAlive(entity)) return;
        GetPool<T>().Remove(entity.Id);
    }

    // ---------------------------------------------------------------------
    // まとめて処理する (一番数の少ない型の配列を回し、他の型は番号で引く)
    // ---------------------------------------------------------------------

    public void ForEach<T1>(ForEachAction<T1> action) where T1 : struct
    {
        var pool       = GetPool<T1>();
        var entities   = pool.Entities;
        var components = pool.Components;
        for (int i = 0; i < entities.Length; i++)
        {
            if (_inactive[entities[i].Id]) continue;   // 無効な物は飛ばす (ED2)
            action(entities[i], ref components[i]);
        }
    }

    public void ForEach<T1, T2>(ForEachAction<T1, T2> action) where T1 : struct where T2 : struct
    {
        var p1 = GetPool<T1>();
        var p2 = GetPool<T2>();
        var entities = p1.Count <= p2.Count ? p1.Entities : p2.Entities;
        for (int i = 0; i < entities.Length; i++)
        {
            var id = entities[i].Id;
            if (!p1.Has(id) || !p2.Has(id) || _inactive[id]) continue;
            action(entities[i], ref p1.Get(id), ref p2.Get(id));
        }
    }

    public void ForEach<T1, T2, T3>(ForEachAction<T1, T2, T3> action) where T1 : struct where T2 : struct where T3 : struct
    {
        var p1 = GetPool<T1>();
        var p2 = GetPool<T2>();
        var p3 = GetPool<T3>();
        var smallest = Math.Min(p1.Count, Math.Min(p2.Count, p3.Count));
        var entities = smallest == p1.Count ? p1.Entities : smallest == p2.Count ? p2.Entities : p3.Entities;
        for (int i = 0; i < entities.Length; i++)
        {
            var id = entities[i].Id;
            if (!p1.Has(id) || !p2.Has(id) || !p3.Has(id) || _inactive[id]) continue;
            action(entities[i], ref p1.Get(id), ref p2.Get(id), ref p3.Get(id));
        }
    }

    private void ThrowIfDead(Entity entity)
    {
        if (!IsAlive(entity)) throw new InvalidOperationException($"{entity} is not alive.");
    }
}
