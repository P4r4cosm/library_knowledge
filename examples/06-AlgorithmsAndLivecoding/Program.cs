using AlgorithmsAndLivecoding;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException($"Assertion failed: {message}");
}

// 1. Prefix Sum + HashMap (с отрицательными числами)
Assert(AlgorithmsKit.SubarraySumEqualsK([1, -1, 1, 1, 1], 2) == 4, "SubarraySumEqualsK");

// 2. Sliding Window
Assert(AlgorithmsKit.LengthOfLongestSubstring("abba") == 2, "LongestSubstring abba");
Assert(AlgorithmsKit.LengthOfLongestSubstring("abcabcbb") == 3, "LongestSubstring abcabcbb");

// 3. Monotonic Stack
Assert(AlgorithmsKit.LargestRectangleArea([2, 1, 5, 6, 2, 3]) == 10, "LargestRectangleArea");

// 4. Binary Search on Answer
Assert(AlgorithmsKit.MinEatingSpeed([3, 6, 7, 11], 8) == 4, "MinEatingSpeed");

// 5. Topological Sort
int[] order = AlgorithmsKit.FindCourseOrder(4, [[1, 0], [2, 0], [3, 1], [3, 2]]);
Assert(order.Length == 4 && order[0] == 0 && order[3] == 3, "TopologicalSort valid");
Assert(AlgorithmsKit.FindCourseOrder(2, [[1, 0], [0, 1]]).Length == 0, "TopologicalSort cycle");

// 6. Dijkstra
Assert(AlgorithmsKit.NetworkDelayTime([[2, 1, 1], [2, 3, 1], [3, 4, 1]], 4, 2) == 2, "Dijkstra");

// 7. DP: Coin Change (где жадный алгоритм на [1, 3, 4] -> 6 ошибся бы!)
Assert(AlgorithmsKit.CoinChange([1, 3, 4], 6) == 2, "CoinChange [1,3,4]->6");

// 8. LRU Cache
var lru = new LruCache(2);
lru.Put(1, 10);
lru.Put(2, 20);
Assert(lru.Get(1) == 10, "LRU Get(1)");
lru.Put(3, 30); // вытесняет ключ 2
Assert(lru.Get(2) == -1 && lru.Get(3) == 30, "LRU eviction");

// 9. DSU
var dsu = new DisjointSetUnion(4);
Assert(dsu.Union(0, 1) && dsu.Union(1, 2) && !dsu.Union(0, 2), "DSU cycle detection");
Assert(dsu.Components == 2, "DSU component count");

// 10. Sliding Window Rate Limiter с контролируемым TimeProvider
var clock = new ManualTimeProvider();
var limiter = new SlidingWindowRateLimiter(limit: 2, TimeSpan.FromSeconds(10), clock);
Assert(limiter.TryAcquire("user-1"), "RateLimiter #1");
Assert(limiter.TryAcquire("user-1"), "RateLimiter #2");
Assert(!limiter.TryAcquire("user-1"), "RateLimiter #3 blocked");
Assert(limiter.TryAcquire("user-2"), "RateLimiter independent client");
clock.Advance(TimeSpan.FromSeconds(11));
Assert(limiter.TryAcquire("user-1"), "RateLimiter after window expiry");

Console.WriteLine("All 10 Algorithms & Livecoding checks PASSED.");

sealed class ManualTimeProvider : TimeProvider
{
    private long _ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref _ticks);
    public void Advance(TimeSpan delta) => Interlocked.Add(ref _ticks, delta.Ticks);
}
