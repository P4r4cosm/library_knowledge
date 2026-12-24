---
title: "KISS, YAGNI и DRY (Rule of Three): как не утонуть в преждевременных абстракциях"
short_title: "KISS, YAGNI и DRY"
section: "09-architecture"
order: 4
read_time: "11 мин"
logos: ["csharp", "dotnet"]
tags: ["kiss", "yagni", "dry", "architecture", "refactoring", "clean-code"]
summary: "Детальный разбор принципов простоты и контроля сложности: KISS, YAGNI, правильный и разрушительный DRY, правило трёх, Law of Demeter и цена неверной абстракции."
---

> [!problem] Проблема в продакшене
> В новом .NET-проекте команда решила «сразу сделать по-взрослому и без дублирования»: завели обобщённый `BaseCrudService<TEntity, TDto, TCreate, TUpdate, TFilter>` с 10 виртуальными хуками, слой `IRepository<T>` поверх EF Core и общий пакет `Company.Shared.Models` на все сервисы. Через 8 месяцев у каждой сущности появились свои правила: базовый сервис оброс флагами `bool skipValidation`, `bool bypassSoftDelete`, `bool customTransaction`, а правка одного поля в `Order` требует прохода по 7 файлам и ломает сборку соседних модулей.

Главная цель принципов **KISS**, **YAGNI** и **DRY** — минимизировать **когнитивную нагрузку** (сколько контекста разработчик должен держать в голове, чтобы безопасно внести правку).

---

## 1. KISS — Keep It Simple, Stupid

**Прямолинейное решение, которое легко прочитать, отладить и удалить, почти всегда выгоднее «хитрого» или универсального.**

Сложность бывает двух видов (Ф. Брукс, *No Silver Bullet*):
- **Сущностная сложность (Essential):** заложена в самом бизнесе (налоговые правила, расчёт процентов, распределённая консистентность) — её нельзя убрать, можно только изолировать.
- **Случайная сложность (Accidental):** мы создали её сами (лишние слои прокси, «магическая» рефлексия, глубокое наследование, хитрые однострочники). **KISS бьёт именно по случайной сложности!**

### Конкретные техники KISS в C# / .NET

1. **Early Return (Guard Clauses) вместо «лесенки» вложенных `if`:**
   ```csharp
   // ПЛОХО: 4 уровня вложенности — мозг держит все условия в стеке одновременно
   public decimal CalculateDiscount(Order? order, Customer? customer)
   {
       if (order != null)
       {
           if (customer != null && customer.IsActive)
           {
               if (order.Total > 1000m)
               {
                   return customer.IsVip ? order.Total * 0.15m : order.Total * 0.05m;
               }
           }
       }
       return 0m;
   }

   // KISS: линейный поток чтения сверху вниз
   public decimal CalculateDiscount(Order? order, Customer? customer)
   {
       if (order is null || customer is not { IsActive: true }) return 0m;
       if (order.Total <= 1000m) return 0m;

       return customer.IsVip ? order.Total * 0.15m : order.Total * 0.05m;
   }
   ```

2. **Явный код вместо «умного» LINQ-акробатизма:**
   Цепочка `.Select().Zip().Aggregate()` из 8 строк нередко медленнее (лишние аллокации замыканий — см. [[dotnet-memory-gc|Память и GC]]), хуже отлаживается в дебаггере и читается в 3 раза дольше обычного `foreach`.

3. **Композиция вместо иерархий наследования:**
   Наследование создаёт самую сильную форму связанности (**Fragile Base Class**). Правка `protected`-метода в `BaseService` незаметно ломает 2 из 14 наследников. Выделяйте независимые сервисы и передавайте их через конструктор (композиция).

4. **Локальность поведения (Locality of Behavior):**
   Код, который меняется вместе, должен лежать рядом (см. [[architecture-vsa-clean-modmonolith|Vertical Slice Architecture]]). Если ради понимания `POST /orders` нужно открыть 6 проектов — KISS нарушен.

---

## 2. YAGNI — You Aren't Gonna Need It

**Не реализуйте функциональность и расширяемость до тех пор, пока в них нет подтверждённой потребности.**

### Почему код «на будущее» стоит дорого (Cost of Carrying)
Неиспользуемый код — это не «бесплатный актив», а **долг с ежедневными процентами**:
1. **Стоимость написания и тестирования** прямо сейчас (задерживает релиз реальных фич).
2. **Налог на сопровождение:** каждый будущий рефакторинг вынужден тащить и обновлять мёртвые абстракции.
3. **Неверное предсказание будущего:** когда через год требование действительно приходит, оно почти всегда отличается от того, что вы угадывали заранее — и «заложенную гибкость» всё равно приходится ломать.

### Граница: что ЯВЛЯЕТСЯ нарушением YAGNI, а что НЕТ

| Нарушение YAGNI (лишнее «на вырост») | НЕ нарушение YAGNI (инженерная база) |
| :--- | :--- |
| Слой `IRepository<T>` «вдруг сменим PostgreSQL на MongoDB» | Корректная схема БД, внешние ключи и базовые [[sql-indexes-internals|индексы]] |
| Собственный DSL / плагинный движок вместо 3 классов C# | Проброс `CancellationToken` и таймауты на `HttpClient` |
| Нарезка на 12 микросервисов для команды из 4 человек | Чёткие границы модулей ([[architecture-vsa-clean-modmonolith|Modular Monolith]]) |
| Мультитенантность и локализация на 10 языков «про запас» | Структурированное логирование ([[opentelemetry-dotnet|OpenTelemetry]]) и [[testing-xunit-testcontainers|тесты]] |
| `MediatR` + `AutoMapper` для 5 простых CRUD-эндпоинтов | Идемпотентность платежей и [[concurrency-locking-idempotency|Optimistic Concurrency]] |

**Критерий отличия:** инженерную базу **очень дорого** прикручивать задним числом (после потери данных или на 500 эндпоинтах), а бизнес-абстракции и точки расширения легко извлечь рефакторингом в тот день, когда появится второй реальный сценарий.

---

## 3. DRY — Don't Repeat Yourself (и опасность ложного DRY)

Оригинальное определение (Э. Хант, Д. Томас):
> **«Каждая единица знания должна иметь единственное, однозначное, авторитетное представление в системе».**

Обрати внимание на слово **знания** (knowledge / business rule), а не **строк кода**!

### Хороший DRY vs Разрушительный (случайный) DRY

```csharp
// РАЗРУШИТЕЛЬНЫЙ DRY: склеили модель создания заказа, модель отчёта и модель доставки
// только потому, что в первый месяц у них совпали 5 полей!
public sealed class OrderModel
{
    public Guid Id { get; set; }
    public string CustomerEmail { get; set; } = "";
    public decimal Total { get; set; }
    // Через 6 месяцев модель превратилась в свалку взаимоисключающих nullable-полей:
    public string? TrackingNumber { get; set; }   // нужно только доставке
    public decimal? AccountingVat { get; set; }   // нужно только бухгалтерии
    public bool SkipStockCheck { get; set; }      // костыль для импорта из 1С
}
```

```csharp
// ЗДОРОВЫЙ ПОДХОД:
// 1. Разные контракты (API Request / Response / Read-DTO / Модели разных модулей) НЕ склеиваем!
public sealed record CreateOrderRequest(string CustomerEmail, List<OrderLineInput> Lines);
public sealed record ShippingLabelDto(Guid OrderId, string Address, string TrackingNumber);

// 2. А единое БИЗНЕС-ПРАВИЛО (формула расчёта НДС) живёт строго в одном месте (истинный DRY!):
public static class VatPolicy
{
    public const decimal StandardRate = 0.20m;
    public static decimal Calculate(decimal netAmount, bool isTaxExempt) =>
        isTaxExempt ? 0m : Math.Round(netAmount * StandardRate, 2, MidpointRounding.AwayFromZero);
}
```

### Правило трёх (Rule of Three) и принцип AHA (Avoid Hasty Abstractions)
1. **1-й раз:** напишите код прямо и локально.
2. **2-й раз:** если встретился похожий код в другом сценарии — не спешите сразу выносить общий базовый класс. Небольшое дублирование допустимо, пока не станет ясно, развиваются ли эти куски синхронно или расходятся.
3. **3-й раз:** если это действительно **одно и то же правило**, которое 3 раза придётся менять синхронно — выделяйте чистую абстракцию (сервис, метод-расширение, [[patterns-behavioral-dotnet|Strategy]] или спецификацию).

**Принцип Сэнди Метц:** *«Дублирование намного дешевле, чем неправильная абстракция».*
Если общая функция начала принимать булевы флаги-переключатели поведения (`bool isExport, bool legacyFormat, bool fromAdmin`), это симптом неверного DRY. Правильный шаг — **инлайнить** (скопировать обратно в вызывающие места) и разделить на два простых специализированных метода!

---

## 4. Сопутствующий принцип: Law of Demeter (Закон Деметры)

**«Разговаривай только с ближайшими друзьями, а не с друзьями друзей»** — избегай длинных «поездов вызовов» (`Train Wreck`):

```csharp
// НАРУШЕНИЕ: вызывающий код знает всю внутреннюю структуру 4 классов!
var city = order.Customer.PrimaryAddress.Region.CityName;

// ЧИЩЕ (Tell, Don't Ask): просим сам объект дать нужный результат или выполнить действие
var city = order.GetDeliveryCity();
```

*(Важное исключение: fluent-цепочки вроде LINQ `list.Where(...).Select(...)` и `StringBuilder.Append(...).Append(...)` **не** нарушают Law of Demeter, потому что каждый шаг возвращает тот же тип/коллекцию, а не лезет во внутренние кишки чужих сущностей.)*

---

## Частые ошибки

> [!warning] Типичные перекосы на практике
> 1. **KISS как оправдание отсутствия архитектуры:** «простой код» ≠ один контроллер на 1 500 строк без разделения доменной логики, валидации и тестов. Простота достигается ясной структурой, а не её отсутствием.
> 2. **Общий NuGet `Company.Common` со всеми моделями сразу:** попытка убрать «дублирование DTO» между микросервисами связывает их релизные циклы намертво — любая правка ломает все сервисы одновременно.
> 3. **Чрезмерное увлечение `bool`-флагами в одном методе:** метод `GetOrders(bool includeItems, bool onlyPaid, bool forAdmin, bool withArchive)` намного сложнее, чем 2–3 понятных метода с говорящими именами (`GetAdminOrdersAsync`, `GetCustomerPaidOrdersAsync`).

---

## Практическое задание

> [!practice] Задача
> На код-ревью пришёл общий метод из `Company.Shared`, который используется в трёх местах (витрина сайта, админка и экспорт для бухгалтерии):
> ```csharp
> public async Task<List<OrderDto>> LoadOrdersAsync(
>     Guid? customerId,
>     bool includeCancelled,
>     bool includeSensitiveAuditFields,
>     bool useNoTracking,
>     bool calculateExportVat)
> {
>     IQueryable<Order> q = db.Orders;
>     if (useNoTracking) q = q.AsNoTracking();
>     if (customerId.HasValue) q = q.Where(o => o.CustomerId == customerId);
>     if (!includeCancelled) q = q.Where(o => o.Status != OrderStatus.Cancelled);
>     var list = await q.Include(o => o.Items).Include(o => o.AuditLogs).ToListAsync();
>     // ... далее 40 строк маппинга с if (includeSensitiveAuditFields) и if (calculateExportVat)
> }
> ```
> Назови 4 конкретные проблемы этого кода (с точки зрения KISS, DRY, производительности и безопасности) и предложи правильную структуру.

<details>
<summary>Показать разбор и решение</summary>

**4 проблемы:**
1. **Ложный DRY (4 булевых флага):** три совершенно разных сценария (публичная витрина, админка, бухгалтерский экспорт) насильно склеены в один метод — любое изменение в бухгалтерии рискует сломать витрину.
2. **Безопасность (утечка данных):** один неверный `true` в вызове с витрины отдаст клиенту `SensitiveAuditFields` — и при этом `Include(o => o.AuditLogs)` всё равно выгружает аудит-логи из БД даже когда флаг `false`!
3. **Производительность ([[ef-core-query-optimization|Cartesian Explosion]] и лишние колонки):** `Include(Items)` + `Include(AuditLogs)` перемножают строки в SQL, хотя витрине не нужен аудит, а `OrderDto` вообще не требует Change Tracker (`useNoTracking` здесь бессмысленный флаг).
4. **Нечитаемые вызовы:** `LoadOrdersAsync(id, false, false, true, false)` невозможно понять без перехода к определению метода.

**Правильный рефакторинг:**
Разделить на 3 независимых узких запроса (Vertical Slices) с собственными компактными DTO и узкими `.Select(...)` проекциями:
- `GetCustomerOrdersQuery` (витрина: только нужные поля заказа, `AsNoTracking`, без аудита);
- `GetAdminOrdersQuery` (админка: с аудит-информацией и пагинацией [[sql-keyset-pagination|Keyset]]);
- `ExportAccountingOrdersQuery` (бухгалтерия: стриминг `IAsyncEnumerable` + общий доменный расчёт НДС `VatPolicy.Calculate` — вот здесь DRY уместен!).
</details>

**См. также:** [[solid-principles-dotnet|Принципы SOLID]], [[architecture-vsa-clean-modmonolith|Clean vs VSA vs Modular Monolith]], [[patterns-creational-dotnet|Порождающие паттерны]], [[patterns-behavioral-dotnet|Поведенческие паттерны]].
