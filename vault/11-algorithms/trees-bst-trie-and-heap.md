---
title: "Деревья (DFS/BFS), BST, Trie и кучи (PriorityQueue в .NET)"
short_title: "Деревья, BST, Trie и PriorityQueue"
section: "11-algorithms"
order: 5
read_time: "17 мин"
logos: ["csharp", "leetcode", "dotnet"]
tags: ["algorithms", "trees", "bst", "trie", "heap", "priority-queue"]
summary: "Рекурсивные и итеративные обходы деревьев, паттерн Bottom-Up DFS (Diameter, LCA, Max Path Sum), свойства BST, префиксное дерево Trie и работа с PriorityQueue<TElement, TPriority> в .NET 10."
---

> [!problem] Типовые ошибки на деревьях и приоритетных очередях
> В задаче «проверить, является ли бинарное дерево валидным BST» кандидат сравнивает узел только с его непосредственными детьми (`left.val < node.val < right.val`) — и пропускает нарушение глубоко в правом поддереве, где лист меньше корня. А в задачах на Top-K или слияние `K` отсортированных потоков вместо `PriorityQueue` пересортировывают весь список на каждой итерации, получая `O(N * K log K)` вместо `O(N log K)`.

Деревья и кучи — одни из самых предсказуемых тем на лайвкодинге: подавляющее большинство задач строится на 4 чётких шаблонах: **DFS с возвратом агрегата**, **BFS по уровням**, **Trie для строк** и **Min/Max Heap** (`PriorityQueue<T, P>`). В продакшене эти же структуры лежат в основе [[sql-indexes-internals|B-Tree индексов БД]], маршрутизаторов HTTP и планировщиков таймеров.

---

## 1. Бинарные деревья: DFS и BFS шаблоны

```csharp
public sealed class TreeNode(int val = 0, TreeNode? left = null, TreeNode? right = null)
{
    public int val = val;
    public TreeNode? left = left;
    public TreeNode? right = right;
}
```

### 1.1. Три порядка DFS и когда какой нужен
- **Preorder (`Node -> Left -> Right`)**: передача состояния **сверху вниз** (путь от корня, копирование/сериализация дерева, валидация BST с границами `(min, max)`).
- **Inorder (`Left -> Node -> Right`)**: для **BST даёт строго отсортированную последовательность** (LC #230 Kth Smallest in BST, восстановление/проверка порядка).
- **Postorder (`Left -> Right -> Node`)**: агрегация **снизу вверх** (высота, диаметр, проверка сбалансированности, удаление дерева, `Max Path Sum`, `LCA`).

### 1.2. Итеративный Inorder DFS (когда интервьюер запрещает рекурсию)
Рекурсивный DFS падает с `StackOverflowException` на вырожденном дереве глубиной `10^5`. Итеративный шаблон с явным `Stack<TreeNode>` легко решает и `Kth Smallest` за `O(H + K)`:

```csharp
// LC #230: Kth Smallest Element in a BST — итеративный Inorder с ранней остановкой
// Time: O(H + K), Space: O(H)
public static int KthSmallest(TreeNode root, int k)
{
    var stack = new Stack<TreeNode>();
    TreeNode? curr = root;

    while (curr is not null || stack.Count > 0)
    {
        while (curr is not null)
        {
            stack.Push(curr);
            curr = curr.left; // идём максимально влево
        }

        curr = stack.Pop();
        if (--k == 0)
            return curr.val;

        curr = curr.right;
    }

    throw new ArgumentOutOfRangeException(nameof(k));
}
```

### 1.3. BFS по уровням (Level-Order Traversal)
Ключевая деталь: **фиксируйте `int levelSize = queue.Count` перед внутренним циклом `for`**, чтобы чётко отделять текущий уровень дерева от следующего! Это сразу решает Level Order (LC #102), Right Side View (LC #199 — берём элемент при `i == levelSize - 1`) и минимальную глубину дерева.

```csharp
// LC #102: Binary Tree Level Order Traversal
// Time: O(N), Space: O(W), где W <= N/2 — максимальная ширина уровня
public static IList<IList<int>> LevelOrder(TreeNode? root)
{
    var levels = new List<IList<int>>();
    if (root is null) return levels;

    var queue = new Queue<TreeNode>();
    queue.Enqueue(root);

    while (queue.Count > 0)
    {
        int levelSize = queue.Count;
        var currentLevel = new List<int>(levelSize);

        for (int i = 0; i < levelSize; i++)
        {
            TreeNode node = queue.Dequeue();
            currentLevel.Add(node.val);

            if (node.left is not null) queue.Enqueue(node.left);
            if (node.right is not null) queue.Enqueue(node.right);
        }

        levels.Add(currentLevel);
    }

    return levels;
}
```

---

## 2. Три ключевых паттерна на деревьях

### 2.1. Валидация BST через сужение диапазона `(min, max)` (LC #98)
Узел `node` в BST обязан удовлетворять ограничениям **всех своих предков**, а не только родителя. Используйте `long` (или `int?`), потому что в тестах LeetCode значения узлов бывают равны `int.MinValue` и `int.MaxValue`!

```csharp
public static bool IsValidBst(TreeNode? root) =>
    Validate(root, long.MinValue, long.MaxValue);

private static bool Validate(TreeNode? node, long minExclusive, long maxExclusive)
{
    if (node is null) return true;
    if (node.val <= minExclusive || node.val >= maxExclusive) return false;

    return Validate(node.left, minExclusive, node.val)
        && Validate(node.right, node.val, maxExclusive);
}
```

### 2.2. Разделение «что возвращаем родителю» и «что обновляем в глобальном ответе»
Классический приём для **Diameter of Binary Tree (LC #543)** и **Binary Tree Maximum Path Sum (LC #124, Hard)**:
- Путь, **проходящий через узел `node` с разворотом** (`left + node + right`), может быть ответом всей задачи, но **не может быть продлён наверх к родителю** (иначе получится развилка, а не путь!).
- Поэтому функция `Dfs(node)` обновляет внешний `maxSum = Math.Max(maxSum, leftGain + node.val + rightGain)`, а родителю возвращает **только одну лучшую ветвь**: `node.val + Math.Max(leftGain, rightGain)`!

```csharp
// LC #124: Binary Tree Maximum Path Sum
// Time: O(N), Space: O(H)
public static int MaxPathSum(TreeNode root)
{
    int best = int.MinValue;

    int MaxDownwardGain(TreeNode? node)
    {
        if (node is null) return 0;

        // Отрицательные подветви выгодно вообще не брать -> Math.Max(0, ...)
        int leftGain = Math.Max(0, MaxDownwardGain(node.left));
        int rightGain = Math.Max(0, MaxDownwardGain(node.right));

        // Кандидат на глобальный ответ: дуга через текущий узел
        int throughNode = node.val + leftGain + rightGain;
        if (throughNode > best) best = throughNode;

        // Наверх можно отдать только один луч!
        return node.val + Math.Max(leftGain, rightGain);
    }

    MaxDownwardGain(root);
    return best;
}
```

### 2.3. Lowest Common Ancestor (LCA, LC #236)
Пост-ордер рекурсия за `O(N)`:
- Если `root == null || root == p || root == q` → вернуть `root`.
- Ищем `left = Lca(root.left, p, q)` и `right = Lca(root.right, p, q)`.
- Если **оба** не `null` → `p` и `q` лежат в разных поддеревьях, значит `root` — их наименьший общий предок!
- Иначе возвращаем не-`null` ветвь (`left ?? right`).

---

## 3. Префиксное дерево (Trie)

**Признак в условии:** автодополнение, словарь с поиском по префиксу (`StartsWith`), поиск слов в матрице с wildcard `.` (LC #211, #212), IP-маршрутизация (Longest Prefix Match).

- Для алфавита `'a'..'z'` массив `TrieNode?[] Children = new TrieNode[26]` быстрее `Dictionary<char, TrieNode>` и даёт `O(L)` на вставку и поиск, где `L` — длина слова (не зависит от числа слов `N` в словаре!).
- Для произвольного Unicode используйте `Dictionary<char, TrieNode>`.

```csharp
// LC #208: Implement Trie (Prefix Tree)
public sealed class Trie
{
    private sealed class Node
    {
        public readonly Node?[] Next = new Node?[26];
        public bool IsWord;
    }

    private readonly Node _root = new();

    public void Insert(string word)
    {
        Node cur = _root;
        foreach (char c in word)
        {
            int idx = c - 'a';
            cur = cur.Next[idx] ??= new Node();
        }
        cur.IsWord = true;
    }

    public bool Search(string word) => FindNode(word)?.IsWord == true;

    public bool StartsWith(string prefix) => FindNode(prefix) is not null;

    private Node? FindNode(string s)
    {
        Node cur = _root;
        foreach (char c in s)
        {
            Node? next = cur.Next[c - 'a'];
            if (next is null) return null;
            cur = next;
        }
        return cur;
    }
}
```

---

## 4. Куча (Heap) и `PriorityQueue<TElement, TPriority>` в .NET

### Устройство и особенности в .NET 6–10
- В .NET `PriorityQueue<TElement, TPriority>` реализована как **4-арная min-heap** поверх массива структур `(TElement, TPriority)` — лучше cache locality, чем у бинарной кучи.
- **`Enqueue` / `Dequeue`:** `O(log N)`.
- **`Peek`:** `O(1)`.
- **Построение из готовой коллекции (`new PriorityQueue(items)`):** работает за **`O(N)`** (алгоритм Флойда `Heapify`), а не `O(N log N)`!
- **Важный метод `EnqueueDequeue(element, priority)`:** вставляет и выталкивает минимум за **один** просев вниз вместо двух — идеально для паттерна Top-K!

### 4.1. Паттерн Top-K (за `O(N log K)` и `O(K)` памяти)
Частая путаница: чтобы найти **K НАИБОЛЬШИХ** элементов, нужна **MIN-HEAP** размера `K`!
Почему? На вершине min-heap лежит *самый маленький из текущих K лучших*. Как только приходит новый элемент больше вершины — выкидываем слабое звено за `O(log K)`. В конце в куче остаются ровно `K` крупнейших элементов.

```csharp
// LC #215: Kth Largest Element in an Array через Min-Heap размера K
// Time: O(N log K), Space: O(K)
public static int FindKthLargest(int[] nums, int k)
{
    var minHeap = new PriorityQueue<int, int>(k + 1);

    foreach (int x in nums)
    {
        if (minHeap.Count < k)
        {
            minHeap.Enqueue(x, x);
        }
        else if (x > minHeap.Peek())
        {
            minHeap.EnqueueDequeue(x, x); // 1 просев вместо Enqueue + Dequeue!
        }
    }

    return minHeap.Peek();
}
```

### 4.2. Паттерн Two Heaps: медиана в потоке (LC #295, Hard)
Разбиваем все числа потока на две половины:
- **`leftMaxHeap`** (Max-Heap) — хранит **меньшую** половину чисел (на вершине — максимум нижней половины).
- **`rightMinHeap`** (Min-Heap) — хранит **большую** половину чисел (на вершине — минимум верхней половины).
- **Инвариант баланса:** `leftMaxHeap.Count == rightMinHeap.Count` либо `leftMaxHeap.Count == rightMinHeap.Count + 1`.
- Тогда `AddNum` работает за **`O(log N)`**, а `FindMedian` — за **`O(1)`**!

```csharp
// LC #295: Find Median from Data Stream
public sealed class MedianFinder
{
    private readonly PriorityQueue<int, int> _lowMax = new(Comparer<int>.Create((a, b) => b.CompareTo(a)));
    private readonly PriorityQueue<int, int> _highMin = new();

    public void AddNum(int num)
    {
        // 1. Всегда пропускаем через _lowMax, чтобы гарантировать _lowMax.Peek() <= _highMin.Peek()
        _lowMax.Enqueue(num, num);
        int moved = _lowMax.Dequeue();
        _highMin.Enqueue(moved, moved);

        // 2. Восстанавливаем баланс размеров: _lowMax >= _highMin
        if (_highMin.Count > _lowMax.Count)
        {
            int back = _highMin.Dequeue();
            _lowMax.Enqueue(back, back);
        }
    }

    public double FindMedian() =>
        _lowMax.Count > _highMin.Count
            ? _lowMax.Peek()
            : (_lowMax.Peek() + (double)_highMin.Peek()) / 2.0;
}
```

### 4.3. Паттерн Merge K Sorted Lists (LC #23, Hard)
Кладём головы всех `K` непустых списков в Min-Heap по значению узла (`O(K)` памяти). На каждом шаге извлекаем минимальный узел за `O(log K)`, прицепляем к результату и кладём в кучу его `node.next` (если не `null`). Итого: **`O(N log K)`**, где `N` — суммарное число узлов.

---

## 5. Подборка задач LeetCode для практики

| # | Задача на LeetCode | Уровень | Паттерн и ключевая идея |
| :-: | :--- | :---: | :--- |
| 1 | [226. Invert Binary Tree](https://leetcode.com/problems/invert-binary-tree/) | Easy | Базовый DFS / BFS обмен детей |
| 2 | [104. Maximum Depth of Binary Tree](https://leetcode.com/problems/maximum-depth-of-binary-tree/) | Easy | Рекурсивная высота и итеративный BFS |
| 3 | [543. Diameter of Binary Tree](https://leetcode.com/problems/diameter-of-binary-tree/) | Easy | Bottom-Up DFS: глобальный `left + right`, возврат `1 + max(left, right)` |
| 4 | [110. Balanced Binary Tree](https://leetcode.com/problems/balanced-binary-tree/) | Easy | Возврат `-1` как сигнал дисбаланса за один проход `O(N)` (без `O(N^2)`!) |
| 5 | [102. Binary Tree Level Order Traversal](https://leetcode.com/problems/binary-tree-level-order-traversal/) | Medium | BFS с фиксацией `levelSize` |
| 6 | [199. Binary Tree Right Side View](https://leetcode.com/problems/binary-tree-right-side-view/) | Medium | BFS (последний в уровне) или обратный Preorder (`Right -> Left`) |
| 7 | [98. Validate Binary Search Tree](https://leetcode.com/problems/validate-binary-search-tree/) | Medium | Передача `(min, max)` в `long` |
| 8 | [235. Lowest Common Ancestor of a BST](https://leetcode.com/problems/lowest-common-ancestor-of-a-binary-search-tree/) | Medium | Итеративный спуск по свойству BST за `O(H)` и `O(1)` памяти |
| 9 | [236. Lowest Common Ancestor of a Binary Tree](https://leetcode.com/problems/lowest-common-ancestor-of-a-binary-tree/) | Medium | Postorder DFS для произвольного дерева |
| 10 | [230. Kth Smallest Element in a BST](https://leetcode.com/problems/kth-smallest-element-in-a-bst/) | Medium | Итеративный Inorder с остановкой на K-м узле |
| 11 | [105. Construct Binary Tree from Preorder and Inorder](https://leetcode.com/problems/construct-binary-tree-from-preorder-and-inorder-traversal/) | Medium | Корень из Preorder + индекс в `Dictionary` по Inorder → `O(N)` |
| 12 | [124. Binary Tree Maximum Path Sum](https://leetcode.com/problems/binary-tree-maximum-path-sum/) | Hard | Bottom-Up DFS с обнулением отрицательных веток |
| 13 | [297. Serialize and Deserialize Binary Tree](https://leetcode.com/problems/serialize-and-deserialize-binary-tree/) | Hard | Preorder с маркером `"#"` для `null` |
| 14 | [208. Implement Trie (Prefix Tree)](https://leetcode.com/problems/implement-trie-prefix-tree/) | Medium | Базовая реализация префиксного дерева |
| 15 | [212. Word Search II](https://leetcode.com/problems/word-search-ii/) | Hard | Trie + [[backtracking-and-dynamic-programming|Backtracking]] по матрице + удаление найденных листьев |
| 16 | [703. Kth Largest Element in a Stream](https://leetcode.com/problems/kth-largest-element-in-a-stream/) | Easy | Min-Heap фиксированного размера `K` |
| 17 | [973. K Closest Points to Origin](https://leetcode.com/problems/k-closest-points-to-origin/) | Medium | Max-Heap размера `K` по `x*x + y*y` (без `Math.Sqrt`!) |
| 18 | [23. Merge k Sorted Lists](https://leetcode.com/problems/merge-k-sorted-lists/) | Hard | `PriorityQueue<ListNode, int>` за `O(N log K)` |
| 19 | [295. Find Median from Data Stream](https://leetcode.com/problems/find-median-from-data-stream/) | Hard | Two Heaps (`lowMax` + `highMin`) |

---

## 6. Грабли на интервью

> [!warning] Частые ошибки
> 1. **Сравнение в `Validate BST` с `int.MinValue` / `int.MaxValue`.** Если в дереве один узел со значением `int.MaxValue`, проверка `node.val < int.MaxValue` вернёт `false`! Используйте `long.MinValue / long.MaxValue` или `int?`.
> 2. **Инверсия приоритета через `-priority` в `PriorityQueue`.** При `priority == int.MinValue` унарный минус `-int.MinValue` переполняется и остаётся `int.MinValue`! Всегда передавайте `Comparer<int>.Create((a, b) => b.CompareTo(a))`.
> 3. **Квадратичная проверка сбалансированности дерева (LC #110).** Вызывать `GetHeight(left)` и `GetHeight(right)` в каждом узле — это `O(N^2)` на вырожденном дереве. Считайте высоту и баланс за один Postorder-проход.
> 4. **В `PriorityQueue` нет быстрого удаления произвольного элемента.** Если нужно удалять элементы из «скользящей» кучи (например, Sliding Window Median), используйте **Lazy Deletion** (словарь отложенных удалений + очистка на `Peek`) или `SortedSet<(int Value, int Index)>`.

---

## 7. Практическое задание

> [!practice] Задача: Слияние `K` отсортированных массивов логов по timestamp (вариация LC #23)
> Есть `K` сервисов, каждый отдаёт уже отсортированный массив записей `record LogEntry(long Timestamp, string Message)`. Нужно вернуть единый отсортированный поток `IEnumerable<LogEntry>` (лениво, без загрузки всех `N` записей в один массив, см. [[ienumerable-materialization]]).
>
> Реализуйте метод `MergeSortedLogs(IReadOnlyList<IReadOnlyList<LogEntry>> streams)` на C# (`.NET 10`) за **`O(N log K)` по времени и `O(K)` дополнительной памяти**.

<details>
<summary>Показать разбор и решение</summary>

### Идея
В `PriorityQueue` храним кортеж `(int StreamIndex, int ItemIndex)` с приоритетом `Timestamp`. Одновременно в памяти кучи находится **не более `K` элементов** — по одному текущему кандидату от каждого стрима. Итератор `yield return` отдаёт записи потоково.

```csharp
public readonly record struct LogEntry(long Timestamp, string Message);

public static IEnumerable<LogEntry> MergeSortedLogs(
    IReadOnlyList<IReadOnlyList<LogEntry>> streams)
{
    var heap = new PriorityQueue<(int StreamIdx, int ItemIdx), long>(streams.Count);

    for (int s = 0; s < streams.Count; s++)
    {
        if (streams[s].Count > 0)
            heap.Enqueue((s, 0), streams[s][0].Timestamp);
    }

    while (heap.Count > 0)
    {
        var (streamIdx, itemIdx) = heap.Dequeue();
        yield return streams[streamIdx][itemIdx];

        int nextIdx = itemIdx + 1;
        if (nextIdx < streams[streamIdx].Count)
        {
            heap.Enqueue((streamIdx, nextIdx), streams[streamIdx][nextIdx].Timestamp);
        }
    }
}
```
- **Time:** `O(N log K)`, где `N` — суммарное число логов.
- **Auxiliary Space:** `O(K)` — размер кучи равен числу источников (идеально для merge-стадии в системах логирования вроде [[loki-vs-elasticsearch|Loki]] и сортировки больших файлов External Merge Sort).

</details>
