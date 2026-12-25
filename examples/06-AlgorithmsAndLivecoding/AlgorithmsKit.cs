using System.Collections.Concurrent;

namespace AlgorithmsAndLivecoding;

/// <summary>
/// Подборка проверенных шаблонов алгоритмов, структур данных и прикладных задач лайвкодинга на .NET 10.
/// Соответствует разделу vault/11-algorithms/.
/// </summary>
public static class AlgorithmsKit
{
    // LC #560: Subarray Sum Equals K (Prefix Sum + HashMap, работает с отрицательными числами)
    public static int SubarraySumEqualsK(int[] nums, int k)
    {
        var prefixCounts = new Dictionary<long, int> { [0] = 1 };
        long sum = 0;
        int total = 0;

        foreach (int x in nums)
        {
            sum += x;
            if (prefixCounts.TryGetValue(sum - k, out int matches))
                total += matches;

            prefixCounts[sum] = prefixCounts.GetValueOrDefault(sum) + 1;
        }

        return total;
    }

    // LC #3: Longest Substring Without Repeating Characters (Sliding Window)
    public static int LengthOfLongestSubstring(string s)
    {
        var lastSeen = new Dictionary<char, int>();
        int left = 0, best = 0;

        for (int right = 0; right < s.Length; right++)
        {
            char c = s[right];
            if (lastSeen.TryGetValue(c, out int prev) && prev >= left)
                left = prev + 1;

            lastSeen[c] = right;
            best = Math.Max(best, right - left + 1);
        }

        return best;
    }

    // LC #84: Largest Rectangle in Histogram (Monotonic Stack)
    public static int LargestRectangleArea(int[] heights)
    {
        var stack = new Stack<int>();
        int maxArea = 0;

        for (int i = 0; i <= heights.Length; i++)
        {
            int curHeight = i == heights.Length ? 0 : heights[i];
            while (stack.Count > 0 && curHeight < heights[stack.Peek()])
            {
                int h = heights[stack.Pop()];
                int leftBound = stack.Count == 0 ? -1 : stack.Peek();
                maxArea = Math.Max(maxArea, h * (i - leftBound - 1));
            }
            stack.Push(i);
        }

        return maxArea;
    }

    // LC #875: Koko Eating Bananas (Binary Search on Answer)
    public static int MinEatingSpeed(int[] piles, int h)
    {
        int left = 1;
        int right = piles.Max();

        while (left < right)
        {
            int mid = left + (right - left) / 2;
            long hours = 0;
            foreach (int p in piles)
                hours += (p + mid - 1L) / mid;

            if (hours <= h) right = mid;
            else left = mid + 1;
        }

        return left;
    }

    // LC #210: Course Schedule II (Kahn's Topological Sort)
    public static int[] FindCourseOrder(int numCourses, int[][] prerequisites)
    {
        var graph = new List<int>[numCourses];
        for (int i = 0; i < numCourses; i++) graph[i] = new List<int>();
        var inDegree = new int[numCourses];

        foreach (int[] edge in prerequisites)
        {
            graph[edge[1]].Add(edge[0]);
            inDegree[edge[0]]++;
        }

        var queue = new Queue<int>();
        for (int i = 0; i < numCourses; i++)
            if (inDegree[i] == 0) queue.Enqueue(i);

        int[] order = new int[numCourses];
        int idx = 0;
        while (queue.Count > 0)
        {
            int u = queue.Dequeue();
            order[idx++] = u;
            foreach (int v in graph[u])
                if (--inDegree[v] == 0) queue.Enqueue(v);
        }

        return idx == numCourses ? order : [];
    }

    // LC #743: Network Delay Time (Dijkstra with PriorityQueue + Lazy Deletion)
    public static int NetworkDelayTime(int[][] times, int n, int k)
    {
        var graph = new List<(int To, int Weight)>[n + 1];
        for (int i = 1; i <= n; i++) graph[i] = new List<(int, int)>();
        foreach (int[] t in times) graph[t[0]].Add((t[1], t[2]));

        int[] dist = new int[n + 1];
        Array.Fill(dist, int.MaxValue);
        dist[k] = 0;

        var pq = new PriorityQueue<(int Node, int Dist), int>();
        pq.Enqueue((k, 0), 0);

        while (pq.Count > 0)
        {
            var (u, d) = pq.Dequeue();
            if (d > dist[u]) continue;

            foreach (var (v, w) in graph[u])
            {
                int nd = d + w;
                if (nd < dist[v])
                {
                    dist[v] = nd;
                    pq.Enqueue((v, nd), nd);
                }
            }
        }

        int max = 0;
        for (int i = 1; i <= n; i++)
        {
            if (dist[i] == int.MaxValue) return -1;
            max = Math.Max(max, dist[i]);
        }
        return max;
    }

    // LC #322: Coin Change (1D Bottom-Up DP)
    public static int CoinChange(int[] coins, int amount)
    {
        int inf = amount + 1;
        int[] dp = new int[amount + 1];
        Array.Fill(dp, inf);
        dp[0] = 0;

        for (int a = 1; a <= amount; a++)
        {
            foreach (int coin in coins)
            {
                if (coin <= a && dp[a - coin] + 1 < dp[a])
                    dp[a] = dp[a - coin] + 1;
            }
        }

        return dp[amount] > amount ? -1 : dp[amount];
    }
}

// LC #146: LRU Cache за O(1)
public sealed class LruCache
{
    private sealed class Node(int key, int value)
    {
        public int Key = key;
        public int Value = value;
        public Node? Prev;
        public Node? Next;
    }

    private readonly int _capacity;
    private readonly Dictionary<int, Node> _map;
    private readonly Node _head = new(0, 0);
    private readonly Node _tail = new(0, 0);

    public LruCache(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _map = new Dictionary<int, Node>(capacity);
        _head.Next = _tail;
        _tail.Prev = _head;
    }

    public int Get(int key)
    {
        if (!_map.TryGetValue(key, out Node? node)) return -1;
        MoveToFront(node);
        return node.Value;
    }

    public void Put(int key, int value)
    {
        if (_map.TryGetValue(key, out Node? existing))
        {
            existing.Value = value;
            MoveToFront(existing);
            return;
        }

        if (_map.Count == _capacity)
        {
            Node lru = _tail.Prev!;
            Remove(lru);
            _map.Remove(lru.Key);
        }

        var fresh = new Node(key, value);
        InsertAfterHead(fresh);
        _map[key] = fresh;
    }

    private void MoveToFront(Node node) { Remove(node); InsertAfterHead(node); }
    private static void Remove(Node node) { node.Prev!.Next = node.Next; node.Next!.Prev = node.Prev; }
    private void InsertAfterHead(Node node)
    {
        node.Next = _head.Next;
        node.Prev = _head;
        _head.Next!.Prev = node;
        _head.Next = node;
    }
}

// DSU (Union-Find) с Path Halving + Union by Size
public sealed class DisjointSetUnion
{
    private readonly int[] _parent;
    private readonly int[] _size;
    public int Components { get; private set; }

    public DisjointSetUnion(int n)
    {
        _parent = new int[n];
        _size = new int[n];
        Components = n;
        for (int i = 0; i < n; i++) { _parent[i] = i; _size[i] = 1; }
    }

    public int Find(int x)
    {
        while (_parent[x] != x)
        {
            _parent[x] = _parent[_parent[x]];
            x = _parent[x];
        }
        return x;
    }

    public bool Union(int x, int y)
    {
        int rx = Find(x), ry = Find(y);
        if (rx == ry) return false;
        if (_size[rx] < _size[ry]) (rx, ry) = (ry, rx);
        _parent[ry] = rx;
        _size[rx] += _size[ry];
        Components--;
        return true;
    }
}

// Прикладной лайвкодинг: потокобезопасный Sliding Window Rate Limiter с TimeProvider
public sealed class SlidingWindowRateLimiter
{
    private sealed class ClientBucket
    {
        public readonly Lock Sync = new();
        public readonly Queue<long> Timestamps = new();
    }

    private readonly int _limit;
    private readonly long _windowTicks;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, ClientBucket> _buckets = new(StringComparer.Ordinal);

    public SlidingWindowRateLimiter(int limit, TimeSpan window, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        _limit = limit;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _windowTicks = (long)(window.TotalSeconds * _timeProvider.TimestampFrequency);
    }

    public bool TryAcquire(string clientKey)
    {
        ClientBucket bucket = _buckets.GetOrAdd(clientKey, static _ => new ClientBucket());
        long now = _timeProvider.GetTimestamp();
        long cutoff = now - _windowTicks;

        using (bucket.Sync.EnterScope())
        {
            while (bucket.Timestamps.Count > 0 && bucket.Timestamps.Peek() <= cutoff)
                bucket.Timestamps.Dequeue();

            if (bucket.Timestamps.Count >= _limit)
                return false;

            bucket.Timestamps.Enqueue(now);
            return true;
        }
    }
}
