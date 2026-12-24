---
title: "Порождающие паттерны в .NET: Factory, Abstract Factory, Builder, Singleton, Prototype и Object Pool"
short_title: "Порождающие паттерны (GoF)"
section: "09-architecture"
order: 5
read_time: "14 мин"
logos: ["csharp", "dotnet"]
tags: ["design-patterns", "gof", "factory", "builder", "singleton", "prototype", "object-pool", "csharp"]
summary: "Подробный разбор порождающих паттернов в .NET 10: отличия Simple Factory, Factory Method и Abstract Factory, Step Builder, потокобезопасный Singleton vs DI, Prototype и ObjectPool."
---

> [!problem] Проблема в продакшене
> В коде конструкторы сервисов и DTO принимают по 8–10 параметров (легко перепутать два `string` или `decimal`), объекты инициализируются в 3 шага через публичные сеттеры (и падают позже с `NullReferenceException`), а создание клиентов для двух платёжных систем размазано по `new` в шести разных классах — при этом однажды по ошибке клиент Stripe вызвали вместе с верификатором вебхуков от ЮKassa.

Порождающие паттерны отделяют **логику создания и сборки объектов** от бизнес-кода, который ими пользуется. В современном `.NET 10` часть классических схем GoF вытеснена возможностями языка (`record`, `required init`) и DI-контейнером, но понимание механики и границ применимости остаётся критически важным.

---

## 1. Simple Factory vs Factory Method vs Abstract Factory

Эти три варианта постоянно путают — хотя решают они разные задачи.

### 1.1. Simple Factory (Простая фабрика / Static Factory Method)
Не входит в канонический список GoF, но в C# встречается чаще всего: скрывает сложную валидацию или выбор реализации за читаемым именем метода.

```csharp
// Статические фабричные методы на доменной сущности:
// в отличие от конструктора имеют говорящее имя и могут возвращать Result/валидировать!
public sealed class Money
{
    public decimal Amount { get; }
    public string Currency { get; }

    private Money(decimal amount, string currency) => (Amount, Currency) = (amount, currency);

    public static Money Rub(decimal amount) => Create(amount, "RUB");
    public static Money Zero(string currency) => new(0m, currency);

    public static Money Create(decimal amount, string currency)
    {
        if (amount < 0) throw new ArgumentOutOfRangeException(nameof(amount));
        if (currency.Length != 3) throw new ArgumentException("Ожидается ISO-код из 3 букв");
        return new Money(amount, currency.ToUpperInvariant());
    }
}
```

### 1.2. Factory Method (Фабричный метод) и DI-фабрика в .NET
**Задача:** делегировать выбор конкретного типа реализации на этап рантайма (по параметру запроса, заголовку, конфигу) или создавать короткоживущие ресурсы (`IDbContextFactory<AppDbContext>`, `IHttpClientFactory`) из долгоживущего кода без нарушения [[di-lifetimes-captive-dependency|DI Lifetimes]].

В `.NET 8–10` фабрики идеально реализуются через **Keyed Services** (соблюдая OCP из [[solid-principles-dotnet|SOLID]]):

```csharp
public interface IReportExporter
{
    string ContentType { get; }
    byte[] Export(ReportData data);
}

public sealed class PdfExporter : IReportExporter
{
    public string ContentType => "application/pdf";
    public byte[] Export(ReportData data) => ...;
}

public sealed class CsvExporter : IReportExporter
{
    public string ContentType => "text/csv";
    public byte[] Export(ReportData data) => ...;
}

// Program.cs:
builder.Services.AddKeyedTransient<IReportExporter, PdfExporter>("pdf");
builder.Services.AddKeyedTransient<IReportExporter, CsvExporter>("csv");
builder.Services.AddSingleton<IReportExporterFactory, ReportExporterFactory>();

// Узкая фабрика — единственное место, где используется IServiceProvider:
public interface IReportExporterFactory
{
    IReportExporter Create(string format);
}

public sealed class ReportExporterFactory(IServiceProvider sp) : IReportExporterFactory
{
    public IReportExporter Create(string format) =>
        sp.GetKeyedService<IReportExporter>(format.ToLowerInvariant())
        ?? throw new ArgumentException($"Неподдерживаемый формат: {format}");
}
```

### 1.3. Abstract Factory (Абстрактная фабрика)
**Задача:** создавать **согласованное семейство** зависимых объектов так, чтобы их нельзя было случайно перепутать между собой!

```text
                       ┌─────────────────────────┐
                       │ IPaymentProviderFactory │
                       └───────────┬─────────────┘
                  ┌────────────────┴────────────────┐
                  ▼                                 ▼
     ┌────────────────────────┐        ┌─────────────────────────┐
     │ StripeProviderFactory  │        │ YooKassaProviderFactory │
     ├────────────────────────┤        ├─────────────────────────┤
     │ CreateClient()         │        │ CreateClient()          │
     │ CreateWebhookVerifier()│        │ CreateWebhookVerifier() │
     │ CreateRefundService()  │        │ CreateRefundService()   │
     └────────────────────────┘        └─────────────────────────┘
```

```csharp
public interface IPaymentProviderFactory
{
    IPaymentClient CreateClient();
    IWebhookSignatureVerifier CreateWebhookVerifier();
}

public sealed class StripeProviderFactory(IHttpClientFactory http, IOptions<StripeOpts> opts)
    : IPaymentProviderFactory
{
    public IPaymentClient CreateClient() => new StripePaymentClient(http.CreateClient("stripe"), opts.Value);
    public IWebhookSignatureVerifier CreateWebhookVerifier() => new StripeHmacVerifier(opts.Value.WebhookSecret);
}
```

В самом .NET классическая Abstract Factory — `System.Data.Common.DbProviderFactory`: `NpgsqlFactory` создаёт согласованную тройку `NpgsqlConnection`, `NpgsqlCommand`, `NpgsqlParameter`, а `SqlClientFactory` — аналогичную тройку для MS SQL.

---

## 2. Builder (Строитель): Fluent, Step Builder и `IOptions`

**Задача:** пошагово сконструировать сложный объект с множеством опциональных параметров и не допустить создания «полусобранного» невалидного состояния.

В экосистеме .NET Builder используется повсюду: `WebApplicationBuilder`, `DbContextOptionsBuilder`, `StringBuilder`, `UriBuilder`, `PostgreSqlBuilder` в [[testing-xunit-testcontainers|Testcontainers]].

### 2.1. Когда Builder в современном C# НЕ нужен
Для простых конфигов и DTO достаточно `required` + `init` (C# 11+) и встроенного `OptionsBuilder` с валидацией при старте приложения:

```csharp
public sealed class SmtpOptions
{
    [Required] public required string Host { get; init; }
    [Range(1, 65535)] public int Port { get; init; } = 587;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);
}

// В Program.cs — падаем СРАЗУ при старте контейнера, если в конфиге забыли Smtp:Host!
builder.Services.AddOptions<SmtpOptions>()
    .BindConfiguration("Smtp")
    .ValidateDataAnnotations()
    .ValidateOnStart();
```

### 2.2. Step Builder (Пошаговый билдер с проверкой на этапе компиляции)
Когда у объекта есть строгий порядок обязательных шагов (например, нельзя вызвать `.Build()`, не задав `From` и `To`), каждый шаг возвращает **отдельный интерфейс** со следующими допустимыми методами:

```csharp
public interface IEmailFromStep { IEmailToStep From(string address); }
public interface IEmailToStep { IEmailBodyStep To(string address); }
public interface IEmailBodyStep
{
    IEmailBodyStep WithSubject(string subject);
    EmailEnvelope Build(string body);
}

public sealed class EmailBuilder : IEmailFromStep, IEmailToStep, IEmailBodyStep
{
    private string _from = "";
    private string _to = "";
    private string _subject = "(без темы)";

    private EmailBuilder() { }
    public static IEmailFromStep Create() => new EmailBuilder();

    public IEmailToStep From(string address) { _from = address; return this; }
    public IEmailBodyStep To(string address) { _to = address; return this; }
    public IEmailBodyStep WithSubject(string subject) { _subject = subject; return this; }
    public EmailEnvelope Build(string body) => new(_from, _to, _subject, body);
}

// Компилятор физически не даст забыть .From() или .To()!
var mail = EmailBuilder.Create().From("noreply@shop.local").To("a@b.ru").WithSubject("Чек").Build("OK");
```

### 2.3. Test Data Builder — незаменим в юнит-тестах
Изолирует тесты от изменений конструктора доменной сущности: если у `Order` добавится новое обязательное поле, вы поправите его **в одном билдере**, а не в 80 тестах:

```csharp
public sealed class OrderTestBuilder
{
    private Guid _id = Guid.CreateVersion7();
    private OrderStatus _status = OrderStatus.Pending;
    private readonly List<OrderLine> _lines = [new("SKU-1", 1, 1000m)];

    public OrderTestBuilder WithStatus(OrderStatus status) { _status = status; return this; }
    public OrderTestBuilder WithLines(params OrderLine[] lines) { _lines.Clear(); _lines.AddRange(lines); return this; }
    public Order Build() => new(_id, _status, _lines);
}
```

---

## 3. Singleton: ручная реализация vs DI `AddSingleton`

**Задача:** гарантировать существование ровно одного экземпляра объекта и общую точку доступа (пулы соединений `ConnectionMultiplexer` для Redis, скомпилированные схемы, кэши).

### Как устроен потокобезопасный Singleton в C# без DI (теория и библиотеки)
Если в консольной утилите или низкоуровневой библиотеке нет DI-контейнера, **не пишите устаревший Double-Checked Locking руками** (легко ошибиться с `volatile` / барьерами памяти) — используйте `Lazy<T>`:

```csharp
public sealed class SchemaRegistry
{
    // LazyThreadSafetyMode.ExecutionAndPublication (по умолчанию) гарантирует,
    // что фабрика выполнится ровно 1 раз даже при 100 одновременных потоках!
    private static readonly Lazy<SchemaRegistry> _instance = new(() => new SchemaRegistry());
    public static SchemaRegistry Instance => _instance.Value;

    private SchemaRegistry() { /* тяжёлая инициализация */ }
}
```

### Почему в ASP.NET Core всегда используют DI `AddSingleton`, а НЕ `static Instance`
1. **Явные зависимости:** всё видно в конструкторе, а не спрятано в глобальной статике.
2. **Изоляция тестов:** `static Instance` протекает между параллельными [[testing-xunit-testcontainers|xUnit-тестами]], вызывая плавающие падения.
3. **Управление жизненным циклом:** DI сам вызовет `DisposeAsync()` при Graceful Shutdown хоста (см. [[ratelimiting-channels-shutdown|Graceful Shutdown]]).

**Главное требование к любому Singleton в веб-сервере:** он обязан быть **100% потокобезопасным** (`ConcurrentDictionary`, `ImmutableDictionary`, `Interlocked`, `System.Threading.Lock` в .NET 9/10) и не захватывать `Scoped`-зависимости!

---

## 4. Prototype (Прототип) и Object Pool (`ObjectPool<T>`)

### 4.1. Prototype в современном C#
**Задача:** создавать новые экземпляры клонированием эталонного объекта вместо дорогой инициализации с нуля.

В C# для неизменяемых моделей встроен оператор **`with`** на `record`:
```csharp
public sealed record RetrySettings(int MaxAttempts, TimeSpan BaseDelay, ImmutableArray<int> StatusCodes);

var defaultRetry = new RetrySettings(3, TimeSpan.FromMilliseconds(200), [408, 429, 503]);
var aggressiveRetry = defaultRetry with { MaxAttempts = 5 };
```

### 4.2. Бонус для .NET: Object Pool (`Microsoft.Extensions.ObjectPool`)
Когда создание объекта само по себе дорогое или бьёт по [[dotnet-memory-gc|GC]] (`StringBuilder`, `MemoryStream`, `Regex`-буферы, крупные `byte[]`), вместо создания/клонирования объект **переиспользуют из пула**:

```csharp
// Встроенный пул StringBuilder из Microsoft.Extensions.ObjectPool:
var pool = new DefaultObjectPoolProvider().CreateStringBuilderPool();

var sb = pool.Get();
try
{
    sb.Append("Order:").Append(orderId);
    return sb.ToString();
}
finally
{
    pool.Return(sb); // StringBuilder автоматически очищается (sb.Clear()) и возвращается в пул!
}
```
Для массивов байт/символов аналогично используется `ArrayPool<T>.Shared` (см. [[span-memory-allocations|Zero-Allocation C#]]).

---

## Сводная таблица порождающих паттернов

| Паттерн | Какую боль решает | Современный идиоматичный вид в .NET 10 |
| :--- | :--- | :--- |
| **Simple / Static Factory** | Валидация + говорящее имя создания | `static Money.Create(...)` / `TryParse(...)` |
| **Factory Method** | Выбор реализации в рантайме / создание Scoped из Singleton | `Keyed Services`, `IDbContextFactory<T>`, `IHttpClientFactory` |
| **Abstract Factory** | Создание согласованного семейства объектов | `IPaymentProviderFactory`, `DbProviderFactory` |
| **Builder** | Многошаговая сборка со сложными инвариантами / тесты | `WebApplicationBuilder`, `OptionsBuilder`, `Step Builder`, `Test Data Builder` |
| **Singleton** | Один общий экземпляр на процесс | `services.AddSingleton<T>()` (или `Lazy<T>` вне DI) |
| **Prototype** | Копирование эталона с частичной заменой полей | `record` + `with { ... }` (+ `ImmutableArray<T>`) |
| **Object Pool** | Снижение аллокаций и нагрузки на GC | `ObjectPool<T>`, `ArrayPool<T>.Shared` |

---

## Частые ошибки

> [!warning] Типичные грабли порождающих паттернов
> 1. **Ловушка Shallow Copy в `record with`:** если внутри `record` объявлен обычный мутабельный `List<string>`, то `var copy = orig with { Name = "B" }` скопирует **ссылку на тот же самый `List`**. Добавление элемента в `copy.Tags` незаметно изменит `orig.Tags`! Используйте `ImmutableArray<T>` или явный метод `DeepClone()`.
> 2. **Service Locator вместо фабрики:** внедрять `IServiceProvider` прямо в бизнес-хендлеры ради вызова `sp.GetRequiredService<T>()` — антипаттерн, скрывающий реальные зависимости класса. Ограничивайте `IServiceProvider` только узкими фабриками в Composition Root.
> 3. **Утечка объектов из `ObjectPool` / `ArrayPool`:** забыли `try/finally` с `Return()` — пул теряет смысл; вернули объект с секретами (паролями/токенами) без очистки — утечка данных в другой запрос!
> 4. **Конструктор с I/O (поход в БД или файл внутри `new Foo()`):** конструкторы обязаны быть быстрыми и синхронными. Асинхронную инициализацию выносите в `static Task<Foo> CreateAsync(...)` (как `RabbitMqBusPublisher.CreateAsync` в `examples/02-TransactionalOutbox`).

---

## Практическое задание

> [!practice] Задача
> Сервис интеграции работает с двумя внешними платёжными провайдерами (`Stripe` и `YooKassa`). Для каждого провайдера нужны три согласованных компонента: клиент списания (`IPaymentClient`), проверка подписи вебхука (`IWebhookVerifier`) и парсер кодов ошибок (`IErrorMapper`). Причём один и тот же под ASP.NET Core одновременно обслуживает разных мерчантов (один мерчант работает через Stripe, другой — через YooKassa).
>
> 1. Какой порождающий паттерн гарантирует, что для мерчанта никогда не перепутают клиент Stripe с верификатором ЮKassa?
> 2. Как зарегистрировать это в `.NET 10` DI, чтобы выбирать провайдера по `merchant.ProviderKey` в рантайме?

<details>
<summary>Показать разбор и решение</summary>

1. **Abstract Factory** (`IPaymentProviderFactory`), возвращающая согласованную тройку `IPaymentClient`, `IWebhookVerifier`, `IErrorMapper`.
2. Регистрация в `.NET 10` через **Keyed Services** + тонкий резолвер фабрики:
```csharp
builder.Services.AddKeyedSingleton<IPaymentProviderFactory, StripeProviderFactory>("stripe");
builder.Services.AddKeyedSingleton<IPaymentProviderFactory, YooKassaProviderFactory>("yookassa");

// В сервисе (или узком IPaymentFactoryResolver):
var factory = sp.GetRequiredKeyedService<IPaymentProviderFactory>(merchant.ProviderKey);
var verifier = factory.CreateWebhookVerifier();
var client = factory.CreateClient();
```
Обе сущности гарантированно принадлежат одному провайдеру, а добавление 3-го провайдера не меняет бизнес-код (OCP).
</details>

**См. также:** [[patterns-structural-dotnet|Структурные паттерны]], [[patterns-behavioral-dotnet|Поведенческие паттерны]], [[solid-principles-dotnet|Принципы SOLID]], [[di-lifetimes-captive-dependency|DI Lifetimes]].
