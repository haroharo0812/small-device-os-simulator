namespace RtosSim.Core;

/// <summary>FreeRTOS の heap_1/2/4/5 と、固定長ブロックのメモリプールの「考え方」を再現したもの(コードの写しではない)。</summary>
public enum HeapScheme { Heap1, Heap2, Heap4, Heap5, Pool }

public sealed record HeapBlock(int Offset, int Size, bool Free, int Id, int Region, int Requested);

public sealed record HeapStep(int Index, string Action, bool Ok, int FreeBytes, int LargestFree, int UsedBlocks, int FreeBlocks, IReadOnlyList<HeapBlock> Blocks);

public sealed class HeapSim
{
    public const int Header = 8;      // 32bit 版の管理領域(次ブロックへのポインター + 大きさ)
    public const int Align = 8;       // portBYTE_ALIGNMENT 8 を想定
    public const int MinBlock = Header * 2;

    readonly List<HeapBlock> _blocks = new();
    readonly int[] _regionStart;
    readonly int[] _regionSize;
    int _bump; // heap_1 用

    public HeapScheme Scheme { get; }
    public int Total { get; }
    public int PoolBlockSize { get; }
    public int Failures { get; private set; }
    public int MinEverFree { get; private set; }
    public IReadOnlyList<HeapBlock> Blocks => _blocks;
    public IReadOnlyList<int> RegionStarts => _regionStart;

    public HeapSim(HeapScheme scheme, int total, int poolBlockSize = 256)
    {
        Scheme = scheme;
        Total = total / Align * Align;
        PoolBlockSize = Math.Max(Align, poolBlockSize / Align * Align);
        if (scheme == HeapScheme.Heap5)
        {
            // 離れた 2 つの RAM(例: 本体 SRAM と CCM)を 6:4 で 1 つのヒープとして使う
            var a = Total * 6 / 10 / Align * Align;
            _regionStart = new[] { 0, a };
            _regionSize = new[] { a, Total - a };
        }
        else
        {
            _regionStart = new[] { 0 };
            _regionSize = new[] { Total };
        }
        if (scheme == HeapScheme.Pool)
        {
            var n = Total / PoolBlockSize;
            for (var i = 0; i < n; i++) _blocks.Add(new HeapBlock(i * PoolBlockSize, PoolBlockSize, true, 0, 0, 0));
        }
        else if (scheme != HeapScheme.Heap1)
        {
            for (var r = 0; r < _regionStart.Length; r++)
                _blocks.Add(new HeapBlock(_regionStart[r], _regionSize[r], true, 0, r, 0));
        }
        MinEverFree = FreeBytes;
    }

    static int Round(int n) => (n + Align - 1) / Align * Align;

    public int FreeBytes => Scheme == HeapScheme.Heap1 ? Total - _bump : _blocks.Where(b => b.Free).Sum(b => b.Size);

    /// <summary>次の確保で使える最大の大きさ(管理領域を引いた正味)。</summary>
    public int LargestFree => Scheme switch
    {
        HeapScheme.Heap1 => Math.Max(0, Total - _bump),
        HeapScheme.Pool => _blocks.Any(b => b.Free) ? PoolBlockSize : 0,
        _ => Math.Max(0, _blocks.Where(b => b.Free).Select(b => b.Size).DefaultIfEmpty(0).Max() - Header),
    };

    public bool Alloc(int bytes, int id)
    {
        var ok = Scheme switch
        {
            HeapScheme.Heap1 => AllocBump(bytes, id),
            HeapScheme.Pool => AllocPool(bytes, id),
            HeapScheme.Heap2 => AllocFit(bytes, id, bestFit: true),
            _ => AllocFit(bytes, id, bestFit: false),
        };
        if (!ok) Failures++;
        MinEverFree = Math.Min(MinEverFree, FreeBytes);
        return ok;
    }

    bool AllocBump(int bytes, int id)
    {
        var need = Round(bytes); // heap_1 は解放しないので管理領域を持たない
        if (_bump + need > Total) return false;
        _blocks.Add(new HeapBlock(_bump, need, false, id, 0, bytes));
        _bump += need;
        return true;
    }

    bool AllocPool(int bytes, int id)
    {
        if (bytes > PoolBlockSize) return false;
        var i = _blocks.FindIndex(b => b.Free);
        if (i < 0) return false;
        _blocks[i] = _blocks[i] with { Free = false, Id = id, Requested = bytes };
        return true;
    }

    bool AllocFit(int bytes, int id, bool bestFit)
    {
        var need = Math.Max(MinBlock, Round(bytes + Header));
        var idx = -1;
        for (var i = 0; i < _blocks.Count; i++)
        {
            var b = _blocks[i];
            if (!b.Free || b.Size < need) continue;
            if (idx < 0) { idx = i; if (!bestFit) break; }
            else if (b.Size < _blocks[idx].Size) idx = i;
        }
        if (idx < 0) return false;
        var blk = _blocks[idx];
        if (blk.Size - need >= MinBlock)
        {
            _blocks[idx] = blk with { Size = need, Free = false, Id = id, Requested = bytes };
            _blocks.Insert(idx + 1, new HeapBlock(blk.Offset + need, blk.Size - need, true, 0, blk.Region, 0));
        }
        else
        {
            _blocks[idx] = blk with { Free = false, Id = id, Requested = bytes };
        }
        return true;
    }

    /// <summary>解放。heap_1 は解放できない(false)。heap_2 は隣と結合しない。heap_4/5 は隣の空きと結合する(5 は領域をまたがない)。</summary>
    public bool Free(int id)
    {
        if (Scheme == HeapScheme.Heap1) return false;
        var i = _blocks.FindIndex(b => !b.Free && b.Id == id);
        if (i < 0) return false;
        _blocks[i] = _blocks[i] with { Free = true, Id = 0, Requested = 0 };
        if (Scheme is HeapScheme.Heap4 or HeapScheme.Heap5)
        {
            if (i + 1 < _blocks.Count && _blocks[i + 1].Free && _blocks[i + 1].Region == _blocks[i].Region)
            {
                _blocks[i] = _blocks[i] with { Size = _blocks[i].Size + _blocks[i + 1].Size };
                _blocks.RemoveAt(i + 1);
            }
            if (i > 0 && _blocks[i - 1].Free && _blocks[i - 1].Region == _blocks[i].Region)
            {
                _blocks[i - 1] = _blocks[i - 1] with { Size = _blocks[i - 1].Size + _blocks[i].Size };
                _blocks.RemoveAt(i);
            }
        }
        return true;
    }

    public static string Describe(HeapScheme s) => s switch
    {
        HeapScheme.Heap1 => "heap_1: 確保だけ(解放できない)。前から順に切り出すので速く、時間も一定。起動時にだけ確保する設計に向く。",
        HeapScheme.Heap2 => "heap_2: 最適適合(ちょうど良い大きさの空きを探す)。解放はできるが隣り合う空きを結合しないため、大きさがばらばらだと細切れになる。",
        HeapScheme.Heap4 => "heap_4: 最初適合(前から探す)。解放時に隣の空きと結合するので細切れになりにくい。汎用の定番。",
        HeapScheme.Heap5 => "heap_5: heap_4 と同じ方式で、離れた複数の RAM 領域(例: SRAM と CCM)をまとめて 1 つのヒープにする。最初の確保の前に領域を登録する。",
        HeapScheme.Pool => "メモリプール: 同じ大きさの箱を並べておき 1 個ずつ貸す。細切れにならず時間も一定。ただし箱より大きいものは確保できず、小さいものは箱の余りが無駄になる。",
        _ => "",
    };
}

public enum HeapWorkload { StartupOnly, RandomMessages, MixedLifetime, SameSize }

public static class HeapLab
{
    public static string Describe(HeapWorkload w) => w switch
    {
        HeapWorkload.StartupOnly => "起動時にタスクの管理領域とスタックを確保し、その後は確保も解放もしない(組込みで推奨されるやり方)。",
        HeapWorkload.RandomMessages => "32〜600 バイトの通信メッセージを、ばらばらの順で確保・解放し続ける。",
        HeapWorkload.MixedLifetime => "大きさがばらばらの作業領域(すぐ解放)と小さい記録(しばらく残る)を交互に確保し、時々 3000 バイトを一時確保する。heap_2 は空きを結合しないので、空きの合計は十分でも細切れで失敗する。heap_4 は結合するので通る。",
        HeapWorkload.SameSize => "同じ大きさ(128 バイト)の確保と解放を繰り返す。",
        _ => "",
    };

    public static List<HeapStep> Run(HeapScheme scheme, HeapWorkload work, int total = 16384, int seed = 7, int steps = 240, int poolBlock = 256)
    {
        var heap = new HeapSim(scheme, total, poolBlock);
        var rng = new Random(seed);
        var result = new List<HeapStep>();
        var live = new List<int>();
        var nextId = 1;

        void Record(string action, bool ok) => result.Add(new HeapStep(result.Count, action, ok, heap.FreeBytes, heap.LargestFree,
            heap.Blocks.Count(b => !b.Free), heap.Blocks.Count(b => b.Free), heap.Blocks.ToList()));

        bool Alloc(int bytes, string what)
        {
            var id = nextId++;
            var ok = heap.Alloc(bytes, id);
            if (ok) live.Add(id);
            Record($"確保 {bytes}B ({what})", ok);
            return ok;
        }

        void FreeAt(int index)
        {
            var id = live[index];
            live.RemoveAt(index);
            var ok = heap.Free(id);
            Record(ok ? $"解放 #{id}" : $"解放 #{id}(この方式では解放できない)", ok);
        }

        Record("初期状態", true);
        switch (work)
        {
            case HeapWorkload.StartupOnly:
                var stacks = new[] { 1024, 1024, 768, 2048, 1536, 1024, 512 };
                foreach (var s in stacks)
                {
                    Alloc(96, "タスク管理領域 TCB");
                    Alloc(s, "スタック");
                }
                Alloc(4 * 16 + 80, "キュー");
                break;

            case HeapWorkload.RandomMessages:
                for (var i = 0; i < steps; i++)
                {
                    if (live.Count > 0 && (live.Count > 18 || rng.NextDouble() < 0.45)) FreeAt(rng.Next(live.Count));
                    else Alloc(32 + rng.Next(0, 569), "メッセージ");
                }
                break;

            case HeapWorkload.MixedLifetime:
                var records = new Queue<int>();
                var works = new Queue<int>();
                for (var i = 0; result.Count < steps; i++)
                {
                    if (Alloc(300 + rng.Next(0, 1201), "作業領域")) works.Enqueue(live[^1]);
                    if (Alloc(24 + rng.Next(0, 73), "記録(しばらく残る)")) records.Enqueue(live[^1]);
                    if (records.Count > 20) FreeAt(live.IndexOf(records.Dequeue()));
                    if (works.Count > 2) FreeAt(live.IndexOf(works.Dequeue()));
                    if (i % 4 == 3 && Alloc(3000, "大きな一時確保") && heap.Scheme != HeapScheme.Heap1) FreeAt(live.Count - 1);
                    if (heap.Scheme == HeapScheme.Heap1 && heap.FreeBytes < 64) break;
                }
                break;

            case HeapWorkload.SameSize:
                for (var i = 0; i < steps; i++)
                {
                    if (live.Count > 0 && (live.Count > 30 || rng.NextDouble() < 0.5)) FreeAt(rng.Next(live.Count));
                    else Alloc(128, "固定長");
                }
                break;
        }
        return result;
    }
}
