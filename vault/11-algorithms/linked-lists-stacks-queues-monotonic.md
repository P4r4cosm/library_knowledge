---
title: "Связные списки, стеки, очереди, Monotonic Stack и LRU Cache в C#"
short_title: "Списки, Stack, Monotonic, LRU Cache"
section: "11-algorithms"
order: 3
read_time: "17 мин"
logos: ["csharp", "leetcode", "dotnet"]
tags: ["algorithms", "linked-list", "stack", "monotonic-stack", "lru-cache"]
summary: "Техники работы со связными списками (Dummy Node, Fast & Slow, разворот), монотонный стек и дек для O(N)-задач на ближайший больший элемент, а также полная реализация LRU Cache за O(1)."
---

> [!problem] Почему на задачах со списками и стеками теряют баллы
> В задачах на связные списки кандидаты пишут 4 ветки `if (head == null) ... else if (head.next == null) ...`, теряют ссылку на хвост списка или создают цикл при перестановке указателей. А в задачах вроде «для каждого дня найти, через сколько дней станет теплее» или «наибольший прямоугольник в гистограмме» пишут вложенный цикл `O(N^2)`, не замечая, что **Monotonic Stack** решает их за один линейный проход `O(N)`.

Эта группа структур данных проверяет две ключевые вещи: аккуратную работу со ссылками/инвариантами в памяти и умение поддерживать **упорядоченное подмножество кандидатов** (стек, дек, связный список + хеш-таблица).

---

## 1. Связные списки (Linked Lists): 4 базовых приёма

### 1.1. Dummy (Sentinel) Node — защита от граничных случаев с `head`
Если операция может удалить или заменить `head` (слияние списков, удаление N-го с конца, разбиение списка), **всегда создавайте фиктивный узел** `var dummy = new ListNode(0, head);` и возвращайте `dummy.next`. Это убирает 90% багов с `NullReferenceException`.

### 1.2. Разворот списка in-place (`O(N)` времени, `O(1)` памяти)
Нужны ровно 3 указателя: `prev`, `curr`, `next`. Всегда сначала сохраняйте `curr.next`, и только потом перенаправляйте ссылку!

```csharp
public sealed class ListNode(int val = 0, ListNode? next = null)
{
    public int val = val;
    public ListNode? next = next;
}

// LC #206: Reverse Linked List
public static ListNode? ReverseList(ListNode? head)
{
    ListNode? prev = null;
    ListNode? curr = head;

    while (curr is not null)
    {
        ListNode? next = curr.next; // 1. сохранили хвост
        curr.next = prev;           // 2. развернули стрелку
        prev = curr;                // 3. сдвинули prev
        curr = next;                // 4. сдвинули curr
    }

    return prev;
}
```

### 1.3. Fast & Slow Pointers (алгоритм Флойда «Черепаха и Заяц»)
Два указателя: `slow` шагает на 1 узел, `fast` шагает на 2 узла.

1. **Поиск середины списка:** когда `fast == null || fast.next == null`, указатель `slow` стоит в середине. (Для чётной длины `1->2->3->4`: если стартовать `slow = head, fast = head`, `slow` остановится на `3`; если нужно остановиться на `2` — для разрезания списка пополам — используйте условие `fast.next != null && fast.next.next != null`.)
2. **Обнаружение цикла (LC #141):** если цикл есть, `fast` догоняет `slow` внутри цикла (разрыв сокращается на 1 за каждый шаг).
3. **Поиск точки входа в цикл (LC #142) — почему математика работает:**
   Пусть расстояние от `head` до входа в цикл равно `a`, от входа до точки встречи — `b`, а длина цикла — `C`.
   - `slow` прошёл `a + b`.
   - `fast` прошёл `2(a + b) = a + b + k*C` → значит `a + b = k*C`, откуда **`a = k*C - b`**.
   - Поэтому если после встречи сбросить один указатель в `head`, а второй оставить в точке встречи, и шагать **обоими по 1 шагу**, они встретятся ровно на входе в цикл!

```csharp
// LC #142: Linked List Cycle II — возвращает узел начала цикла или null
public static ListNode? DetectCycle(ListNode? head)
{
    ListNode? slow = head, fast = head;

    while (fast is not null && fast.next is not null)
    {
        slow = slow!.next;
        fast = fast.next.next;

        if (ReferenceEquals(slow, fast))
        {
            ListNode? entry = head;
            while (!ReferenceEquals(entry, slow))
            {
                entry = entry!.next;
                slow = slow!.next;
            }
            return entry;
        }
    }

    return null;
}
```

### 1.4. Слияние комбинаций: Reorder List (LC #143)
Многие «сложные» задачи на списки — это композиция трёх простых примитивов:
`1 -> 2 -> 3 -> 4 -> 5` превратить в `1 -> 5 -> 2 -> 4 -> 3`:
1. Найти середину (Fast & Slow) и **обнулить** `mid.next = null` (иначе получите цикл!).
2. Развернуть вторую половину (`ReverseList`).
3. Слить две половины поочерёдно.

---

## 2. Monotonic Stack (монотонный стек) — убийца `O(N^2)`

**Признак в условии:** «для каждого элемента найти **ближайший справа/слева** элемент, который **больше / меньше** текущего», «температуры», «площадь гистограммы», «сколько дней до скидки», «видимость зданий».

### Идея и доказательство `O(N)`
Мы идём по массиву и храним в стеке **индексы** элементов, для которых ответ ещё не найден.
Например, для «ближайшего большего справа» (Daily Temperatures, LC #739) стек держится **невозрастающим** (убывающим сверху вниз? Нет: снизу к вершине значения **убывают**, то есть на вершине лежит *наименьший* нерешённый элемент):
- Как только приходит `t[i] > t[stack.Peek()]`, мы нашли ответ для `stack.Peek()` — снимаем его со стека (`Pop`) и записываем `i - idx`!
- **Почему это `O(N)`, а не `O(N^2)`?** Каждый индекс попадает в стек (`Push`) **ровно 1 раз** и удаляется из стека (`Pop`) **не более 1 раза**. Всего не более `2N` операций со стеком!

```csharp
// LC #739: Daily Temperatures — через сколько дней будет теплее
// Time: O(N), Space: O(N)
public static int[] DailyTemperatures(int[] temperatures)
{
    int n = temperatures.Length;
    int[] answer = new int[n];
    var stack = new Stack<int>(); // храним ИНДЕКСЫ; значения по ним не возрастают

    for (int i = 0; i < n; i++)
    {
        while (stack.Count > 0 && temperatures[i] > temperatures[stack.Peek()])
        {
            int prevDay = stack.Pop();
            answer[prevDay] = i - prevDay;
        }
        stack.Push(i);
    }

    return answer;
}
```

### Классический Hard: Largest Rectangle in Histogram (LC #84)
Для каждого столбца `h` максимальный прямоугольник, в котором `h` — минимальная высота, простирается от **ближайшего строго меньшего слева** до **ближайшего строго меньшего справа**.
Держим **возрастающий** монотонный стек индексов. Как только приходит столбец `curHeight < heights[stack.Peek()]` (в конце добавим виртуальный столбец высоты `0`, чтобы сбросить весь стек):
- Снимаем вершину `mid = stack.Pop()`, её высота `h = heights[mid]`.
- Правая граница = `i` (не включительно).
- Левая граница = `stack.Count == 0 ? -1 : stack.Peek()` (не включительно).
- Ширина = `i - leftBound - 1`, площадь = `h * width`.

```csharp
// LC #84: Largest Rectangle in Histogram
// Time: O(N), Space: O(N)
public static int LargestRectangleArea(int[] heights)
{
    var stack = new Stack<int>(); // возрастающий стек индексов
    int maxArea = 0;

    for (int i = 0; i <= heights.Length; i++)
    {
        int curHeight = i == heights.Length ? 0 : heights[i];

        while (stack.Count > 0 && curHeight < heights[stack.Peek()])
        {
            int h = heights[stack.Pop()];
            int leftBoundary = stack.Count == 0 ? -1 : stack.Peek();
            int width = i - leftBoundary - 1;
            int area = h * width;
            if (area > maxArea) maxArea = area;
        }

        stack.Push(i);
    }

    return maxArea;
}
```

---

## 3. Monotonic Deque (монотонный дек) — максимум в скользящем окне

В C# нет встроенного массива-дека `ArrayDeque<T>` (в отличие от Java/C++), но на лайвкодинге отлично работает `LinkedList<int>` (или кольцевой буфер `int[]` с `head`/`tail` для zero-alloc).
В задаче **Sliding Window Maximum (LC #239)** нужно находить максимум в каждом окне длины `k` за `O(N)` (вместо `O(N log N)` с кучей):
1. Удаляем с **головы** (`First`) индексы, вышедшие за левую границу окна (`idx <= i - k`).
2. Удаляем с **хвоста** (`Last`) все элементы, которые `<= nums[i]` — они никогда не станут максимумом, потому что `nums[i]` и больше, и «моложе» (проживёт в окне дольше).
3. Добавляем `i` в хвост. Максимум текущего окна всегда лежит в `First`!

```csharp
// LC #239: Sliding Window Maximum
// Time: O(N), Space: O(K)
public static int[] MaxSlidingWindow(int[] nums, int k)
{
    if (nums.Length == 0 || k == 0) return [];

    int[] result = new int[nums.Length - k + 1];
    // Кольцевой буфер индексов вместо LinkedList<int> — 0 аллокаций узлов!
    int[] deque = new int[nums.Length];
    int head = 0, tail = 0; // элементы в [head .. tail)

    for (int i = 0; i < nums.Length; i++)
    {
        // 1. Выкинуть устаревший максимум слева
        if (head < tail && deque[head] <= i - k)
            head++;

        // 2. Поддержать строго убывающий порядок значений
        while (head < tail && nums[deque[tail - 1]] <= nums[i])
            tail--;

        deque[tail++] = i;

        // 3. Окно сформировано
        if (i >= k - 1)
            result[i - k + 1] = nums[deque[head]];
    }

    return result;
}
```

---

## 4. LRU Cache за `O(1)` (LC #146) — главная задача на дизайн структур

Одна из самых частых задач на backend-интервью (и прямой мостик к [[caching-inmemory-vs-redis|политикам вытеснения кэша]]).

### Требования
- `Get(key)` → `O(1)`: вернуть значение (или `-1`) и пометить ключ как **самый недавно использованный** (MRU).
- `Put(key, value)` → `O(1)`: вставить/обновить ключ, сделать его MRU; при превышении `capacity` удалить **самый давно не использовавшийся** (LRU).

### Почему нужны ровно две структуры
- `Dictionary<int, Node>` даёт поиск по ключу за `O(1)`, но не хранит порядок использования.
- **Двусвязный список** даёт перенос известного узла в начало и удаление хвоста за `O(1)`, но не умеет искать по ключу.
- Вместе: в словаре лежит ссылка прямо на узел двусвязного списка!

**Совет для C#:** можно использовать встроенный `LinkedList<(int Key, int Value)>` + `Dictionary<int, LinkedListNode<(int, int)>>`, а можно написать компактный двусвязный список с двумя sentinel-узлами `head` и `tail` — код получается чище и без лишних проверок на `null`:

```csharp
// LC #146: LRU Cache — O(1) Get и Put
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
    private readonly Node _head = new(0, 0); // Sentinel MRU (новые сразу после _head)
    private readonly Node _tail = new(0, 0); // Sentinel LRU (кандидат на удаление перед _tail)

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
        if (!_map.TryGetValue(key, out Node? node))
            return -1;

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
            // Удаляем LRU-узел прямо перед _tail
            Node lru = _tail.Prev!;
            RemoveNode(lru);
            _map.Remove(lru.Key); // Поэтому узел ОБЯЗАН хранить Key!
        }

        var fresh = new Node(key, value);
        InsertAfterHead(fresh);
        _map[key] = fresh;
    }

    private void MoveToFront(Node node)
    {
        RemoveNode(node);
        InsertAfterHead(node);
    }

    private static void RemoveNode(Node node)
    {
        node.Prev!.Next = node.Next;
        node.Next!.Prev = node.Prev;
    }

    private void InsertAfterHead(Node node)
    {
        node.Next = _head.Next;
        node.Prev = _head;
        _head.Next!.Prev = node;
        _head.Next = node;
    }
}
```

> **Обратите внимание на деталь, которую часто забывают:** `Node` обязан хранить не только `Value`, но и **`Key`** — иначе при вытеснении `lru = _tail.Prev` вы не сможете удалить его из `_map` за `O(1)`!

А как сделать этот кэш **потокобезопасным с TTL** в многопоточном ASP.NET Core сервисе — разобрано в [[dotnet-livecoding-applied-tasks|Прикладном лайвкодинге C#]].

---

## 5. Подборка задач LeetCode для практики

| # | Задача на LeetCode | Уровень | Паттерн и ключевая идея |
| :-: | :--- | :---: | :--- |
| 1 | [206. Reverse Linked List](https://leetcode.com/problems/reverse-linked-list/) | Easy | Итеративный и рекурсивный разворот |
| 2 | [21. Merge Two Sorted Lists](https://leetcode.com/problems/merge-two-sorted-lists/) | Easy | Dummy node + два указателя |
| 3 | [141. Linked List Cycle](https://leetcode.com/problems/linked-list-cycle/) | Easy | Fast & Slow pointers |
| 4 | [142. Linked List Cycle II](https://leetcode.com/problems/linked-list-cycle-ii/) | Medium | Поиск входа в цикл по Флойду |
| 5 | [19. Remove Nth Node From End of List](https://leetcode.com/problems/remove-nth-node-from-end-of-list/) | Medium | Dummy node + два указателя с лагом `n` за один проход |
| 6 | [143. Reorder List](https://leetcode.com/problems/reorder-list/) | Medium | Середина + Reverse + слияние |
| 7 | [138. Copy List with Random Pointer](https://leetcode.com/problems/copy-list-with-random-pointer/) | Medium | `Dictionary<Node, Node>` (или interleaving за `O(1)` памяти) |
| 8 | [146. LRU Cache](https://leetcode.com/problems/lru-cache/) | Medium | `Dictionary` + двусвязный список со сторожевыми узлами |
| 9 | [20. Valid Parentheses](https://leetcode.com/problems/valid-parentheses/) | Easy | `Stack<char>`, проверка пустоты стека в конце |
| 10 | [155. Min Stack](https://leetcode.com/problems/min-stack/) | Medium | Стек пар `(val, currentMin)` — `GetMin()` за `O(1)` |
| 11 | [150. Evaluate Reverse Polish Notation](https://leetcode.com/problems/evaluate-reverse-polish-notation/) | Medium | Стек операндов (важен порядок `a - b` и `a / b`!) |
| 12 | [496. Next Greater Element I](https://leetcode.com/problems/next-greater-element-i/) | Easy | Базовый монотонный стек + `Dictionary` |
| 13 | [739. Daily Temperatures](https://leetcode.com/problems/daily-temperatures/) | Medium | Убывающий монотонный стек индексов |
| 14 | [853. Car Fleet](https://leetcode.com/problems/car-fleet/) | Medium | Сортировка по позиции + монотонный стек времени прибытия |
| 15 | [84. Largest Rectangle in Histogram](https://leetcode.com/problems/largest-rectangle-in-histogram/) | Hard | Возрастающий монотонный стек + финальный ноль |
| 16 | [239. Sliding Window Maximum](https://leetcode.com/problems/sliding-window-maximum/) | Hard | Монотонный дек за `O(N)` |

---

## 6. Грабли на интервью

> [!warning] Частые ошибки
> 1. **В `Monotonic Stack` кладут значения вместо индексов.** Значение по индексу всегда можно получить за `O(1)` (`arr[idx]`), а вот расстояние `i - idx` без индекса потеряно.
> 2. **Не разорвали связь `mid.next = null` при делении списка.** Итог — бесконечный цикл при последующем обходе.
> 3. **В Reverse Polish Notation (LC #150) перепутали порядок операндов.** Первым со стека снимается **правый** операнд `b = stack.Pop()`, вторым — **левый** `a = stack.Pop()`, считаем `a - b` и `a / b`.
> 4. **В `Valid Parentheses` забыли проверить `stack.Count == 0` после цикла.** На входе `"((("` цикл не найдёт конфликта, но строка невалидна.

---

## 7. Практическое задание

> [!practice] Задача: Спроектировать MinStack (LC #155) с минимальным расходом памяти
> Реализуйте структуру `MinStack` с операциями `Push(int val)`, `Pop()`, `Top()`, `GetMin()` — **все за строго `O(1)`** по времени.
>
> **Дополнительное требование:** если в стек кладут `100 000` элементов `[1, 2, 3, ..., 100000]`, вспомогательный стек минимумов должен хранить **ровно 1 элемент**, а не `100 000`. Проверьте корректность на дубликатах минимума (например: `Push(2), Push(2), Pop(), GetMin()`).

<details>
<summary>Показать разбор и решение</summary>

### Идея оптимизации памяти
Вместо хранения пары `(val, currentMin)` на каждом элементе заводим второй стек `_mins`, в который кладём пары `(int Value, int Count)` (или кладём `val` каждый раз, когда `val <= _mins.Peek()` — вариант с `<=` простой, а вариант с `(Value, Count)` сжимает даже миллион одинаковых минимумов до одной записи!).

```csharp
public sealed class MinStack
{
    private readonly Stack<int> _values = new();
    private readonly Stack<(int Min, int Count)> _mins = new();

    public void Push(int val)
    {
        _values.Push(val);

        if (_mins.Count == 0 || val < _mins.Peek().Min)
        {
            _mins.Push((val, 1));
        }
        else if (val == _mins.Peek().Min)
        {
            var top = _mins.Pop();
            _mins.Push((top.Min, top.Count + 1));
        }
    }

    public void Pop()
    {
        int removed = _values.Pop();
        if (removed == _mins.Peek().Min)
        {
            var top = _mins.Pop();
            if (top.Count > 1)
                _mins.Push((top.Min, top.Count - 1));
        }
    }

    public int Top() => _values.Peek();

    public int GetMin() => _mins.Peek().Min;
}
```

**Проверка на крайних кейсах:**
- `Push(1), Push(2), ..., Push(100000)` → `_mins.Count == 1`.
- `Push(2), Push(2), Pop(), GetMin()` → на первом `Push(2)` в `_mins` лежит `(2, 1)`, на втором `(2, 2)`, после `Pop()` остаётся `(2, 1)`, `GetMin()` корректно возвращает `2`.
- Сложность всех 4 операций: **`O(1)`** по времени.

</details>
