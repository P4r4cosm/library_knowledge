---
title: "Графы: BFS, DFS, топологическая сортировка, Дейкстра и Union-Find (DSU)"
short_title: "Графы: BFS/DFS, Topo, Dijkstra, DSU"
section: "11-algorithms"
order: 6
read_time: "18 мин"
logos: ["csharp", "leetcode", "dotnet"]
tags: ["algorithms", "graphs", "bfs", "dfs", "dijkstra", "topological-sort", "union-find"]
summary: "Полный набор графовых алгоритмов для лайвкодинга на C#: обходы матриц, Multi-source BFS, 3-цветный DFS и алгоритм Кана (TopoSort), Дейкстра с PriorityQueue (lazy skip), Bellman-Ford и DSU с Path Compression."
---

> [!problem] Почему графовые задачи кажутся сложными и где в них баги
> В задачах на поиск кратчайшего пути по сетке кандидат запускает DFS вместо BFS (получая экспоненциальный перебор всех путей). В алгоритме Дейкстры на C# не находит метода `DecreaseKey` у `PriorityQueue` и теряется. В ориентированном графе зависимостей использует обычный `bool[] visited` для поиска цикла — и получает ложное срабатывание на ромбовидном графе (`A -> B -> D`, `A -> C -> D`), где цикла на самом деле нет!

Почти все графовые задачи на собеседованиях — это 5 стандартных механизмов. Как только вы распознаёте тип графа (ориентированный/неориентированный, взвешенный/невзвешенный, матрица/список рёбер), выбор алгоритма становится однозначным.

---

## 1. Представление графа в C# и выбор алгоритма

### Быстрая матрица выбора

| Задача на графе | Алгоритм | Сложность |
| :--- | :--- | :--- |
| Число компонент связности / «острова» | DFS, BFS или DSU | `O(V + E)` |
| Кратчайший путь (веса всех рёбер = `1`) | **BFS** (волна) | `O(V + E)` |
| Кратчайший путь от *нескольких* источников сразу | **Multi-source BFS** | `O(V + E)` |
| Порядок выполнения задач / цикл в DAG | **Топологическая сортировка** (Kahn BFS или 3-color DFS) | `O(V + E)` |
| Кратчайший путь, веса `>= 0` | **Дейкстра** + `PriorityQueue` | `O((V + E) log V)` |
| Кратчайший путь, веса `< 0` или лимит `<= K` пересадок | **Bellman-Ford** | `O(K * E)` / `O(V * E)` |
| Динамическое объединение компонент / проверка цикла в неориентированном графе / MST | **Union-Find (DSU)** (+ Kruskal) | `O(E * α(V)) ≈ O(E)` |

### Представление в C#
Если вершины пронумерованы `0..n-1`, используйте **массив списков** `List<int>[] graph = new List<int>[n]` (или `List<(int To, int Weight)>[]` для взвешенного) — быстрее и компактнее `Dictionary<int, List<int>>`. Для 2D-сетки граф строить вообще не нужно — соседи вычисляются на лету массивом смещений `static readonly (int dr, int dc)[] Dirs = [(-1, 0), (1, 0), (0, -1), (0, 1)];`.

---

## 2. Grid DFS и Multi-source BFS

### Золотое правило BFS: помечать `visited` ПРИ ДОБАВЛЕНИИ В ОЧЕРЕДЬ!
Если помечать вершину посещённой только после `Dequeue()`, то одна и та же клетка сетки попадёт в очередь от нескольких соседей — число элементов в очереди вырастет экспоненциально (TLE / OOM)!

```csharp
// LC #994: Rotting Oranges — классический Multi-source BFS
// Все гнилые апельсины (2) заражают соседей (1) одновременно за 1 минуту.
// Time: O(R * C), Space: O(R * C)
public static int OrangesRotting(int[][] grid)
{
    int rows = grid.Length, cols = grid[0].Length;
    var queue = new Queue<(int R, int C)>();
    int fresh = 0;

    for (int r = 0; r < rows; r++)
    {
        for (int c = 0; c < cols; c++)
        {
            if (grid[r][c] == 2) queue.Enqueue((r, c));
            else if (grid[r][c] == 1) fresh++;
        }
    }

    if (fresh == 0) return 0;

    ReadOnlySpan<(int dr, int dc)> dirs = [(-1, 0), (1, 0), (0, -1), (0, 1)];
    int minutes = 0;

    while (queue.Count > 0 && fresh > 0)
    {
        int waveSize = queue.Count;
        minutes++;

        for (int i = 0; i < waveSize; i++)
        {
            var (r, c) = queue.Dequeue();
            foreach (var (dr, dc) in dirs)
            {
                int nr = r + dr, nc = c + dc;
                if (nr >= 0 && nr < rows && nc >= 0 && nc < cols && grid[nr][nc] == 1)
                {
                    grid[nr][nc] = 2; // Помечаем СРАЗУ до Enqueue!
                    fresh--;
                    queue.Enqueue((nr, nc));
                }
            }
        }
    }

    return fresh == 0 ? minutes : -1;
}
```

---

## 3. Топологическая сортировка и циклы в ориентированном графе

В реальной разработке это разрешение зависимостей DI-контейнера (см. [[di-lifetimes-captive-dependency]]), порядок сборки проектов MSBuild или порядок выполнения шагов в [[azure-pipelines-yaml|CI/CD пайплайне]].

### Алгоритм Кана (BFS по `inDegree`) — самый чистый для лайвкодинга
1. Для каждой вершины считаем `inDegree[v]` — сколько зависимостей должно быть выполнено *до* `v`.
2. Все вершины с `inDegree[v] == 0` кладём в `Queue<int>`.
3. Достаём `u`, добавляем в `order`, уменьшаем `inDegree[next]` у всех соседей. Если у соседа стало `0` — кладём его в очередь.
4. **Проверка цикла автоматическая:** если в конце `order.Count < numCourses`, значит в графе есть цикл (вершины в цикле никогда не получат `inDegree == 0`)!

```csharp
// LC #210: Course Schedule II
// prerequisites[i] = [course, prereq] означает ребро prereq -> course
// Time: O(V + E), Space: O(V + E)
public static int[] FindOrder(int numCourses, int[][] prerequisites)
{
    var graph = new List<int>[numCourses];
    for (int i = 0; i < numCourses; i++) graph[i] = new List<int>();
    var inDegree = new int[numCourses];

    foreach (int[] edge in prerequisites)
    {
        int course = edge[0], prereq = edge[1];
        graph[prereq].Add(course);
        inDegree[course]++;
    }

    var queue = new Queue<int>();
    for (int i = 0; i < numCourses; i++)
        if (inDegree[i] == 0) queue.Enqueue(i);

    int[] order = new int[numCourses];
    int written = 0;

    while (queue.Count > 0)
    {
        int u = queue.Dequeue();
        order[written++] = u;

        foreach (int v in graph[u])
        {
            if (--inDegree[v] == 0)
                queue.Enqueue(v);
        }
    }

    return written == numCourses ? order : [];
}
```

### Альтернатива: 3-цветный DFS (почему `bool[] visited` не работает!)
В ориентированном графе у вершины должно быть **3 состояния** (`byte[] state`):
- `0` (White) — ещё не посещена;
- `1` (Gray) — **находится в текущем стеке вызовов DFS** (если мы снова попали в `1` — это **цикл**!);
- `2` (Black) — полностью обработана и безопасна (если попали в `2` — это просто другой путь в ромбе, цикла нет!).

---

## 4. Алгоритм Дейкстры в C# (с `PriorityQueue` без `DecreaseKey`)

В стандартной `PriorityQueue<int, int>` нет операции уменьшения ключа `DecreaseKey`. Как пишут Дейкстру на C# правильно и чисто? **Lazy Deletion (ленивый пропуск устаревших записей):**
1. При улучшении расстояния `nd < dist[v]` просто кладём новую пару `(v, nd)` в кучу (старая запись с большим расстоянием остаётся лежать в куче).
2. При извлечении `(u, d)` из кучи первым делом проверяем: **`if (d > dist[u]) continue;`** — если мы уже нашли более короткий путь до `u`, просто пропускаем устаревший дубликат!
3. Общее число записей в куче не превышает `E`, поэтому время остаётся **`O((V + E) log V)`**!

```csharp
// LC #743: Network Delay Time — время доставки сигнала от узла k до всех остальных
// times[i] = [u, v, weight], вершины 1..n, веса >= 0
// Time: O((V + E) log V), Space: O(V + E)
public static int NetworkDelayTime(int[][] times, int n, int k)
{
    var graph = new List<(int To, int Weight)>[n + 1];
    for (int i = 1; i <= n; i++) graph[i] = new List<(int, int)>();
    foreach (int[] t in times)
        graph[t[0]].Add((t[1], t[2]));

    int[] dist = new int[n + 1];
    Array.Fill(dist, int.MaxValue);
    dist[k] = 0;

    var pq = new PriorityQueue<(int Node, int Dist), int>();
    pq.Enqueue((k, 0), 0);

    while (pq.Count > 0)
    {
        var (u, d) = pq.Dequeue();

        // КРИТИЧНО: пропуск устаревшей записи в куче (Lazy Deletion)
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

    int maxTime = 0;
    for (int i = 1; i <= n; i++)
    {
        if (dist[i] == int.MaxValue) return -1;
        if (dist[i] > maxTime) maxTime = dist[i];
    }

    return maxTime;
}
```

### Когда Дейкстра НЕ работает?
1. **Есть рёбра с отрицательным весом:** Дейкстра предполагает, что после извлечения вершины из кучи её расстояние окончательно. При отрицательном ребре путь может стать короче позже. Используйте **Bellman-Ford** (или SPFA).
2. **Ограничение на число рёбер `<= K` (LC #787 Cheapest Flights Within K Stops):** более дорогой путь с меньшим числом пересадок может оказаться единственным допустимым. Решение — модифицированный Bellman-Ford (делать копию массива `dist` на каждом из `K + 1` раундов!).

---

## 5. Union-Find / Disjoint Set Union (DSU)

**Признак в условии:** «объединить аккаунты/города», «динамическая связность», «найти лишнее ребро, создающее цикл», «минимальное остовное дерево (Kruskal MST)».

Две оптимизации делают `Find` и `Union` практически **`O(1)`** (точнее `O(α(N))`, где обратная функция Аккермана `α(N) <= 4` для всех мыслимых `N`):
1. **Path Compression** в `Find`: подвешиваем все пройденные узлы напрямую к корню.
2. **Union by Size / Rank**: меньшее дерево всегда подвешиваем к большему.

```csharp
// Готовый шаблон DSU для любого лайвкодинга (~25 строк)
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
        for (int i = 0; i < n; i++)
        {
            _parent[i] = i;
            _size[i] = 1;
        }
    }

    public int Find(int x)
    {
        while (_parent[x] != x)
        {
            _parent[x] = _parent[_parent[x]]; // Path Halving (итеративно, без рекурсии!)
            x = _parent[x];
        }
        return x;
    }

    // Возвращает false, если x и y УЖЕ были в одной компоненте (значит ребро создаёт цикл!)
    public bool Union(int x, int y)
    {
        int rx = Find(x), ry = Find(y);
        if (rx == ry) return false;

        if (_size[rx] < _size[ry])
            (rx, ry) = (ry, rx);

        _parent[ry] = rx;
        _size[rx] += _size[ry];
        Components--;
        return true;
    }
}
```

---

## 6. Подборка задач LeetCode для практики

| # | Задача на LeetCode | Уровень | Паттерн и ключевая идея |
| :-: | :--- | :---: | :--- |
| 1 | [200. Number of Islands](https://leetcode.com/problems/number-of-islands/) | Medium | Базовый DFS / BFS по матрице |
| 2 | [695. Max Area of Island](https://leetcode.com/problems/max-area-of-island/) | Medium | DFS с возвратом размера компоненты |
| 3 | [994. Rotting Oranges](https://leetcode.com/problems/rotting-oranges/) | Medium | Multi-source BFS по волнам |
| 4 | [542. 01 Matrix](https://leetcode.com/problems/01-matrix/) | Medium | Multi-source BFS от всех нулей одновременно |
| 5 | [133. Clone Graph](https://leetcode.com/problems/clone-graph/) | Medium | `Dictionary<Node, Node>` для обработки циклов при глубоком копировании |
| 6 | [417. Pacific Atlantic Water Flow](https://leetcode.com/problems/pacific-atlantic-water-flow/) | Medium | «Обратный» DFS/BFS от границ океанов вверх по рельефу! |
| 7 | [207. Course Schedule](https://leetcode.com/problems/course-schedule/) | Medium | Поиск цикла в ориентированном графе (Kahn или 3-color DFS) |
| 8 | [210. Course Schedule II](https://leetcode.com/problems/course-schedule-ii/) | Medium | Топологическая сортировка (алгоритм Кана) |
| 9 | [127. Word Ladder](https://leetcode.com/problems/word-ladder/) | Hard | Кратчайший путь в неявном графе слов → BFS (или Bidirectional BFS) |
| 10 | [743. Network Delay Time](https://leetcode.com/problems/network-delay-time/) | Medium | Классический Дейкстра с `PriorityQueue` |
| 11 | [787. Cheapest Flights Within K Stops](https://leetcode.com/problems/cheapest-flights-within-k-stops/) | Medium | Bellman-Ford с копированием `dist` на каждом из `K + 1` шагов |
| 12 | [1631. Path With Minimum Effort](https://leetcode.com/problems/path-with-minimum-effort/) | Medium | Дейкстра по сетке (минимизация `max(effort, abs(h1-h2))`) или Binary Search + BFS |
| 13 | [684. Redundant Connection](https://leetcode.com/problems/redundant-connection/) | Medium | DSU: первое ребро, для которого `Union(u, v) == false` |
| 14 | [547. Number of Provinces](https://leetcode.com/problems/number-of-provinces/) | Medium | Число компонент связности через DSU или DFS |
| 15 | [785. Is Graph Bipartite?](https://leetcode.com/problems/is-graph-bipartite/) | Medium | 2-раскраска графа (BFS/DFS), не забыть про несвязный граф! |
| 16 | [1584. Min Cost to Connect All Points](https://leetcode.com/problems/min-cost-to-connect-all-points/) | Medium | MST: алгоритм Прима (`PriorityQueue`) или Краскала (`Sort + DSU`) |

---

## 7. Грабли на интервью

> [!warning] Частые ошибки
> 1. **Граф может быть несвязным!** В задачах вроде LC #207, #547, #785 нельзя запускать BFS/DFS только от вершины `0` — нужен внешний цикл `for (int i = 0; i < n; i++) if (!visited[i]) ...`.
> 2. **Перепутали направление ребра в `prerequisites`.** `[a, b]` означает «чтобы пройти `a`, сначала нужен `b`» → ребро `b -> a` (`inDegree[a]++`). Всегда проверяйте на примере `[[1, 0]]` → ответ `[0, 1]`.
> 3. **Забыли `if (d > dist[u]) continue;` в Дейкстре.** Без этой строки на плотном графе одна вершина релаксируется многократно, и алгоритм может скатиться до `O(E^2)`.
> 4. **В LC #787 обновили массив `dist` in-place во время одного раунда Bellman-Ford.** Тогда за 1 раунд путь успеет пройти через 2–3 ребра, нарушив лимит `K` пересадок. Всегда читайте из `prevDist`, а пишите в `nextDist`.

---

## 8. Практическое задание

> [!practice] Задача: Слияние учётных записей пользователей (LC #721 Accounts Merge)
> Дан список аккаунтов `accounts`, где `accounts[i][0]` — имя пользователя, а остальные элементы `accounts[i][1..]` — его email-адреса. Два аккаунта принадлежат одному человеку, если у них есть хотя бы один общий email (имена могут совпадать у разных людей!).
>
> Нужно объединить аккаунты каждого человека и вернуть список `[Имя, email1, email2, ...]` с отсортированными email-ами (Ordinal).
>
> Реализуйте решение на C# через **DSU (`DisjointSetUnion`)** и оцените сложность.

<details>
<summary>Показать разбор и решение</summary>

### Идея
Каждая запись `accounts[i]` (индекс `0..n-1`) — вершина в DSU. Заводим словарь `emailToOwnerIndex`:
- Если email встречается впервые — запоминаем `emailToOwnerIndex[email] = i`.
- Если email уже встречался у аккаунта `prevOwner` — делаем `dsu.Union(i, prevOwner)`!
- После прохода группируем все уникальные email-ы по `root = dsu.Find(ownerIdx)`, сортируем их (`StringComparer.Ordinal`) и приписываем `accounts[root][0]` в начало.

```csharp
public static IList<IList<string>> AccountsMerge(IList<IList<string>> accounts)
{
    int n = accounts.Count;
    var dsu = new DisjointSetUnion(n);
    var emailToAccount = new Dictionary<string, int>(StringComparer.Ordinal);

    for (int i = 0; i < n; i++)
    {
        for (int j = 1; j < accounts[i].Count; j++)
        {
            string email = accounts[i][j];
            if (emailToAccount.TryGetValue(email, out int prevAccount))
                dsu.Union(i, prevAccount);
            else
                emailToAccount[email] = i;
        }
    }

    var groups = new Dictionary<int, List<string>>();
    foreach (var (email, accIdx) in emailToAccount)
    {
        int root = dsu.Find(accIdx);
        if (!groups.TryGetValue(root, out var list))
        {
            list = new List<string>();
            groups[root] = list;
        }
        list.Add(email);
    }

    var result = new List<IList<string>>(groups.Count);
    foreach (var (root, emails) in groups)
    {
        emails.Sort(StringComparer.Ordinal);
        var merged = new List<string>(emails.Count + 1) { accounts[root][0] };
        merged.AddRange(emails);
        result.Add(merged);
    }

    return result;
}
```
- **Time:** `O(E log E)` за счёт сортировки email-ов (где `E` — суммарное число email-ов); сам DSU работает почти за `O(E)`.
- **Space:** `O(E)` на словарь и группы.

</details>
