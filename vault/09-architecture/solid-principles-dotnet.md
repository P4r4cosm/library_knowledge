---
title: "Принципы SOLID в .NET: реальный смысл, нарушения и границы применимости"
short_title: "Принципы SOLID в .NET"
section: "09-architecture"
order: 3
read_time: "14 мин"
logos: ["csharp", "dotnet"]
tags: ["solid", "oop", "architecture", "csharp", "clean-code"]
summary: "Подробный разбор всех пяти принципов SOLID на реальных примерах C#/.NET 10: скрытые нарушения контрактов, ковариантность, владение абстракциями и границы применимости."
---

> [!problem] Проблема в продакшене
> В сервисе есть класс `OrderService` на 1 800 строк. В одном методе смешаны проверка бизнес-инвариантов, расчёт НДС, `switch` по пяти платёжным провайдерам, генерация PDF-счёта, отправка SMTP-письма и прямые запросы к EF Core. Любое изменение шаблона письма способно сломать транзакцию оплаты, два разработчика постоянно конфликтуют в одном файле при слиянии веток, а для тестирования простой формулы скидки приходится поднимать 10 моков.

**SOLID** — набор из пяти инженерных эвристик для управления зависимостями и стоимостью изменений в крупных системах. Каждый принцип отвечает на конкретный вопрос: *«Что сломается, когда требования изменятся через полгода?»*

---

## 1. S — Single Responsibility Principle (Принцип единственной ответственности)

### Частая ошибка трактовки
«Класс должен делать ровно одну маленькую вещь (иметь один метод)». Такая трактовка порождает десятки классов-обёрток без смысла и размазывает логику по всему проекту.

### Настоящий смысл (формулировка Р. Мартина)
**«Модуль должен отвечать перед одним и только одним актором (источником изменений)».**

У класса может быть 5–8 тесно связанных методов (высокая связность — **high cohesion**), если все они обслуживают **одну предметную область / одного актора**. И наоборот: класс из 2 методов нарушает SRP, если один метод меняется по требованию бухгалтерии, а второй — по требованию отдела маркетинга.

```csharp
// БЫЛО: 3 разных актора в одном классе (бизнес-правила, инфраструктура БД, внешнее уведомление)
public sealed class OrderService(AppDbContext db, SmtpClient smtp)
{
    public async Task PlaceAsync(Order order, CancellationToken ct)
    {
        // Актор 1: бизнес-логика и налоги
        if (order.Items.Count == 0) throw new InvalidOperationException("Пустой заказ");
        order.VatAmount = order.Total * 0.20m;

        // Актор 2: хранение и Outbox
        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);

        // Актор 3: форматирование HTML и транспорт SMTP
        var html = $"<h1>Заказ #{order.Id} на {order.Total}</h1>";
        await smtp.SendMailAsync("shop@local", order.CustomerEmail, "Заказ", html, ct);
    }
}
```

### Практический индикатор нарушения SRP (Cohesion check)
Посмотри на поля конструктора класса. Если поля `_db` и `_taxRules` используются только в методах `A` и `B`, а поля `_smtp` и `_templateEngine` — только в методе `C`, значит внутри одного класса склеены две независимые ответственности.

```csharp
// СТАЛО: расчёт налогов — чистая доменная логика (тестируется за 0 мс без моков);
// уведомления вынесены за событие / отдельный обработчик через Outbox!
public sealed class OrderTaxCalculator
{
    public decimal CalculateVat(Order order) =>
        order.IsExport ? 0m : Math.Round(order.Total * 0.20m, 2);
}

public sealed class PlaceOrderHandler(AppDbContext db, OrderTaxCalculator taxCalc)
{
    public async Task<Guid> HandleAsync(Order order, CancellationToken ct)
    {
        order.EnsureValid();
        order.SetVat(taxCalc.CalculateVat(order));

        db.Orders.Add(order);
        db.OutboxMessages.Add(OutboxMessage.From(new OrderPlacedEvent(order.Id, order.CustomerEmail)));
        await db.SaveChangesAsync(ct); // атомарно; отправкой письма займётся отдельный воркер!
        return order.Id;
    }
}
```

Подробнее о разделении по сценариям — в [[architecture-vsa-clean-modmonolith|Vertical Slice Architecture]], а о выносе побочных эффектов — в [[transactional-outbox|Transactional Outbox]].

---

## 2. O — Open/Closed Principle (Принцип открытости/закрытости)

**Модуль открыт для расширения (добавления нового поведения), но закрыт для модификации уже протестированного кода.**

### Когда нарушается на практике
В проекте появляются разные способы доставки (`Courier`, `Pickup`, `Post`), потом `Express`, потом `Locker`. Если выбор логики захардкожен в `switch` сразу в 4 местах (расчёт цены, расчёт срока, валидация адреса, генерация этикетки), то добавление одного нового типа требует правки всех 4 файлов — и один из них почти наверняка забудут.

```csharp
// БЫЛО: при каждом новом типе доставки приходится править общий сервис
public decimal Calculate(Order order, string deliveryType) => deliveryType switch
{
    "courier" => order.Total >= 5000m ? 0m : 450m,
    "pickup"  => 0m,
    "post"    => 300m + order.WeightKg * 50m,
    _ => throw new ArgumentOutOfRangeException(nameof(deliveryType))
};
```

```csharp
// СТАЛО: полиморфный контракт + регистрация в DI (Keyed Services в .NET 8-10)
public interface IDeliveryCalculator
{
    decimal CalculateCost(Order order);
    TimeSpan EstimateDuration(Order order);
}

public sealed class CourierDelivery : IDeliveryCalculator
{
    public decimal CalculateCost(Order order) => order.Total >= 5000m ? 0m : 450m;
    public TimeSpan EstimateDuration(Order order) => TimeSpan.FromHours(4);
}

public sealed class PostDelivery : IDeliveryCalculator
{
    public decimal CalculateCost(Order order) => 300m + order.WeightKg * 50m;
    public TimeSpan EstimateDuration(Order order) => TimeSpan.FromDays(5);
}

// Program.cs:
builder.Services.AddKeyedSingleton<IDeliveryCalculator, CourierDelivery>("courier");
builder.Services.AddKeyedSingleton<IDeliveryCalculator, PostDelivery>("post");

// Потребитель закрыт от изменений:
public sealed class CheckoutQuoteService(IServiceProvider sp)
{
    public DeliveryQuote BuildQuote(Order order, string method)
    {
        var calc = sp.GetKeyedService<IDeliveryCalculator>(method)
            ?? throw new ArgumentException($"Неизвестный способ доставки: {method}");
        return new DeliveryQuote(calc.CalculateCost(order), calc.EstimateDuration(order));
    }
}
```

### Важная оговорка: Protected Variations
Невозможно сделать код открытым для *любых* изменений сразу. OCP применяют **точечно** — только вдоль тех осей, которые реально меняются в предметной области (провайдеры оплаты, правила скидок, форматы экспорта). Если вариантов ровно два и они не меняются годами — простой `if` лучше 5 классов (см. [[kiss-yagni-dry|KISS и YAGNI]]).

---

## 3. L — Liskov Substitution Principle (Принцип подстановки Лисков)

**Если код работает с базовым типом `T`, он обязан корректно работать с любым подтипом `S : T`, не зная о конкретном `S` и не делая проверок `if (x is SpecialSubType)`.**

LSP — это принцип **поведенческой совместимости контрактов**. Компилятор C# проверяет только совпадение сигнатур, но **не** проверяет семантику!

### 4 правила контракта LSP

| Правило | Нарушение (баг в рантайме) | Как правильно |
| :--- | :--- | :--- |
| **1. Нельзя усиливать предусловия** | Базовый `IPayment.Charge(decimal amount)` принимает любую сумму `> 0`, а наследник `BankTransferPayment` падает с исключением, если `amount < 1000` | Либо ограничение выносится в контракт (`CanProcess(amount)`), либо это разные контракты |
| **2. Нельзя ослаблять постусловия** | Базовый `IOrderReader.GetAll()` гарантирует непустой список отсортированных заказов; наследник возвращает `null` или перемешанный порядок | Соблюдать обещанный возвращаемый формат и инварианты |
| **3. Нельзя ломать инварианты базового типа** | Наследник отключает валидацию или разрешает отрицательный баланс там, где базовый тип гарантировал `Balance >= 0` | Запрещать переопределение критичных инвариантов (`sealed` / `private set`) |
| **4. Нельзя бросать неожиданные исключения (`NotSupportedException`)** | `ReadOnlyRepository : IRepository` реализует `Save()` через `throw new NotSupportedException()` | Разделять интерфейсы по ролям (ISP) |

### Классический пример из самого .NET BCL
В .NET массив `int[]` реализует `IList<int>`, но вызов `((IList<int>)arr).Add(5)` бросает `NotSupportedException`, а `Stream` имеет свойства `CanRead`, `CanWrite`, `CanSeek` — клиенту приходится проверять флаги, потому что не каждый `Stream` (например, `NetworkStream`) поддерживает `Seek()`. Современные API .NET избегают этого с помощью разделённых интерфейсов: `IReadOnlyList<T>` vs `IList<T>`.

### Связь LSP с вариантностью дженериков в C#
- **Ковариантность (`out T`):** `IEnumerable<Dog>` можно передать туда, где ждут `IEnumerable<Animal>` — безопасно, потому что из `IEnumerable` можно только *читать*.
- **Контравариантность (`in T`):** `IComparer<Animal>` можно передать туда, где ждут `IComparer<Dog>` — безопасно, потому что компаратор умеет сравнивать любых животных, а значит и собак.
- **Инвариантность (`IList<T>`):** нельзя привести `List<Dog>` к `IList<Animal>` — иначе в список собак можно было бы добавить `new Cat()`, сломав типобезопасность!

---

## 4. I — Interface Segregation Principle (Принцип разделения интерфейсов)

**Клиенты не должны зависеть от методов, которые им не нужны.**

«Толстый» интерфейс (`IOrderService` с 18 методами) порождает три проблемы:
1. Любая реализация вынуждена тащить заглушки `NotImplementedException` (нарушение LSP).
2. Изменение сигнатуры одного метода (например, экспорта в Excel) заставляет перекомпилировать и переписывать моки у 15 сервисов, которым нужен был только `GetByIdAsync`.
3. Нарушается принцип минимальных привилегий: read-only дашборд получает доступ к методу `DeleteAllOrdersAsync()`.

```csharp
// БЫЛО: один «божественный» интерфейс
public interface IOrderRepository
{
    Task<Order?> GetAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<Order>> SearchAsync(OrderFilter filter, CancellationToken ct);
    Task AddAsync(Order order, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<byte[]> ExportMonthlyReportAsync(int year, int month, CancellationToken ct);
}

// СТАЛО: узкие ролевые интерфейсы (реализация при этом может остаться в одном классе!)
public interface IOrderReader
{
    Task<Order?> GetAsync(Guid id, CancellationToken ct);
}

public interface IOrderWriter
{
    Task AddAsync(Order order, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
}

public interface IOrderReportExporter
{
    Task<byte[]> ExportMonthlyReportAsync(int year, int month, CancellationToken ct);
}

// Один класс спокойно реализует нужные роли, а потребители видят только свой узкий контракт:
public sealed class EfOrderStore(AppDbContext db) : IOrderReader, IOrderWriter
{
    public Task<Order?> GetAsync(Guid id, CancellationToken ct) => ...;
    public Task AddAsync(Order order, CancellationToken ct) => ...;
    public Task DeleteAsync(Guid id, CancellationToken ct) => ...;
}
```

В ASP.NET Core / DI такой класс регистрируют один раз как Scoped, пробрасывая оба интерфейса на один экземпляр (`AddScoped<EfOrderStore>(); AddScoped<IOrderReader>(sp => sp.GetRequiredService<EfOrderStore>());`).

---

## 5. D — Dependency Inversion Principle (Принцип инверсии зависимостей)

**Модули верхнего уровня (бизнес-правила) не должны зависеть от модулей нижнего уровня (SDK, БД, SMTP, HTTP). Оба должны зависеть от абстракций — причём абстракцию определяет и владеет ею модуль верхнего уровня.**

```text
БЕЗ DIP:   Orders.Domain ────────────────────────► Stripe.Sdk / Npgsql
                          (бизнес привязан к SDK)

С DIP:     Orders.Domain (владеет IPaymentGateway) ◄──── Orders.Infrastructure
                                                         (реализует IPaymentGateway
                                                          через Stripe.Sdk)
```

### Разница между DIP, IoC и DI
- **DIP (Dependency Inversion Principle):** *архитектурный принцип* — куда направлены стрелки зависимостей между слоями.
- **IoC (Inversion of Control):** *общий принцип* — поток управления вызывает твой код (как ASP.NET Core вызывает твой контроллер или `IHostedService`), а не ты сам крутишь главный цикл.
- **DI (Dependency Injection):** *конкретный паттерн* — передача зависимостей снаружи (через конструктор) вместо `new StripeClient()` внутри метода (см. [[di-lifetimes-captive-dependency|DI в ASP.NET Core]]).

### Главная ловушка: «Протекающая абстракция» (Leaky Abstraction)
```csharp
// ЛОЖНЫЙ DIP: интерфейс якобы есть, но он возвращает типы конкретного SDK/ORM!
public interface ICustomerGateway
{
    Task<Stripe.Customer> CreateAsync(Stripe.CustomerCreateOptions options); // Утечка Stripe!
}

// ЧЕСТНЫЙ DIP: контракт оперирует только доменными типами нашего приложения
public interface ICustomerGateway
{
    Task<ExternalCustomerId> CreateAsync(CustomerProfile profile, CancellationToken ct);
}
```

---

## Частые ошибки (когда SOLID вредит проекту)

> [!warning] Антипаттерны фанатичного SOLID
> 1. **Правило «на каждый класс по интерфейсу» (`OrderValidator : IOrderValidator`):** если класс содержит чистую бизнес-логику без внешнего I/O и у него всегда будет одна реализация — интерфейс не даёт инверсии зависимостей, а только удваивает число файлов и ломает навигацию (`F12` в IDE открывает интерфейс вместо реализации). Регистрируйте такой класс напрямую: `AddScoped<OrderValidator>()`.
> 2. **Проверка `if (service is SpecialService)` у вызывающего кода:** верный сигнал, что сломан LSP или не хватает метода в общем контракте.
> 3. **Разрывание высокосвязного кода в пыль (чрезмерный SRP):** когда простой сценарий из 40 строк разбит на 9 микроклассов `Step1Validator`, `Step2Enricher`, `Step3Mapper`, читать и дебажить его становится сложнее, чем монолитный метод (см. [[kiss-yagni-dry|KISS и YAGNI]]).
> 4. **Ложное соблюдение DIP через `IRepository<T>` поверх `DbContext`:** обёртка над EF Core, возвращающая `IQueryable<T>`, не изолирует ORM, но отрезает оптимизации вроде `ExecuteUpdateAsync` и `AsSplitQuery` (см. [[ef-core-query-optimization|EF Core]]).

---

## Практическое задание

> [!practice] Задача
> Проведи ревью следующего фрагмента. Найди нарушения **каждого** из принципов SOLID (минимум 4 из 5) и предложи чистый рефакторинг:
> ```csharp
> public interface INotifier
> {
>     Task SendEmailAsync(SmtpMessage msg);
>     Task SendSmsAsync(string phone, string text);
>     Task SendTelegramAsync(long chatId, string markdown);
> }
>
> public sealed class AlertManager
> {
>     private readonly SmtpNotifier _smtp = new("smtp.corp.local");
>
>     public async Task NotifyAsync(Alert alert, INotifier notifier)
>     {
>         if (alert.Severity == "Critical")
>             await _smtp.SendEmailAsync(new SmtpMessage(alert.To, alert.Body));
>
>         if (notifier is TelegramNotifier tg)
>             await tg.SendTelegramAsync(alert.ChatId, alert.Body);
>         else
>             await notifier.SendSmsAsync(alert.Phone, alert.Body);
>     }
> }
>
> public sealed class TelegramNotifier : INotifier
> {
>     public Task SendEmailAsync(SmtpMessage msg) => throw new NotSupportedException();
>     public Task SendSmsAsync(string phone, string text) => throw new NotSupportedException();
>     public Task SendTelegramAsync(long chatId, string markdown) => ...;
> }
> ```

<details>
<summary>Показать разбор и решение</summary>

**Нарушения:**
1. **ISP:** `INotifier` склеивает 3 несвязанных канала в один жирный интерфейс.
2. **LSP:** `TelegramNotifier` бросает `NotSupportedException` на 2 из 3 методов интерфейса, а `AlertManager` вынужден делать проверку типа `if (notifier is TelegramNotifier)`!
3. **OCP:** добавление нового канала (`Push`, `Slack`) требует изменения и `INotifier`, и `if/else` в `AlertManager`, и всех существующих реализаций.
4. **DIP:** `AlertManager` напрямую делает `new SmtpNotifier("smtp.corp.local")` (жёсткая привязка к инфраструктуре), а интерфейс `INotifier` протекает низкоуровневым типом `SmtpMessage`.
5. **SRP:** `AlertManager` сам решает и политику эскалации (`Critical`), и выбор транспорта, и создание SMTP-клиента.

**Чистый рефакторинг:**
```csharp
public sealed record AlertMessage(string Recipient, string Text, AlertSeverity Severity);

public interface IAlertChannel
{
    bool Supports(AlertSeverity severity);
    Task SendAsync(AlertMessage message, CancellationToken ct);
}

public sealed class EmailAlertChannel(IEmailTransport transport) : IAlertChannel
{
    public bool Supports(AlertSeverity severity) => severity == AlertSeverity.Critical;
    public Task SendAsync(AlertMessage message, CancellationToken ct) =>
        transport.SendAsync(message.Recipient, "Alert", message.Text, ct);
}

public sealed class TelegramAlertChannel(ITelegramBotClient bot) : IAlertChannel
{
    public bool Supports(AlertSeverity severity) => true;
    public Task SendAsync(AlertMessage message, CancellationToken ct) => ...;
}

public sealed class AlertDispatcher(IEnumerable<IAlertChannel> channels)
{
    public async Task DispatchAsync(AlertMessage message, CancellationToken ct)
    {
        foreach (var channel in channels.Where(c => c.Supports(message.Severity)))
            await channel.SendAsync(message, ct);
    }
}
```
Теперь нет `new` на инфраструктуру (DIP), нет `is TelegramNotifier` и `NotSupportedException` (LSP), интерфейс узкий (ISP), а новый канал `SlackAlertChannel` добавляется одной регистрацией в DI без правки `AlertDispatcher` (OCP).
</details>

**См. также:** [[kiss-yagni-dry|KISS, YAGNI и DRY]], [[patterns-creational-dotnet|Порождающие паттерны]], [[patterns-structural-dotnet|Структурные паттерны]], [[patterns-behavioral-dotnet|Поведенческие паттерны]], [[di-lifetimes-captive-dependency|DI в ASP.NET Core]].
