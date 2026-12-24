---
title: "Порождающие паттерны в .NET: Factory, Builder, Singleton и Prototype"
short_title: "Порождающие паттерны (GoF)"
section: "09-architecture"
order: 5
read_time: "7 мин"
logos: ["csharp", "dotnet"]
tags: ["design-patterns", "gof", "factory", "builder", "singleton", "csharp"]
summary: "Как классические порождающие паттерны применяются в современном .NET 10 с учётом DI-контейнера, Keyed Services, IOptions и record-типов."
---

> [!problem] Проблема в продакшене
> В коде создания отчётов и подключений к внешним API конструкторы принимают по 9 параметров, объекты частично инициализируются через сеттеры (и падают с `NullReferenceException` позже), а выбор нужной реализации размазан по `new PdfExporter()` / `new CsvExporter()` в пяти разных местах. При попытке перевести всё на классические учебные схемы GoF с ручным `Singleton.Instance` ломается тестируемость и DI.

В современном `.NET 10` часть порождающих паттернов уже встроена в язык (C# `record`, `required init`) и в DI-контейнер (`IServiceCollection`), поэтому важно знать их **актуальную** форму, а не устаревшие примеры из учебников 1994 года.

## 1. Factory Method и Abstract Factory (Фабрики)

**Когда нужны:**
- Тип создаваемого объекта определяется **в рантайме** (по входному параметру запроса, конфигу или заголовку).
- Требуется создавать короткоживущие ресурсы по требованию внутри долгоживущего сервиса (классический пример — `IDbContextFactory<AppDbContext>` в [[blazor-render-modes|Blazor Server]] или `IHttpClientFactory` из [[httpclient-resilience|HttpClient]]!).

В .NET фабрика обычно опирается на DI-контейнер (особенно удобно с **Keyed Services** из .NET 8–10):

```csharp
public interface IReportExporter
{
    byte[] Export(ReportData data);
}

public sealed class PdfExporter : IReportExporter { public byte[] Export(ReportData d) => ...; }
public sealed class CsvExporter : IReportExporter { public byte[] Export(ReportData d) => ...; }

// Регистрация в Program.cs:
builder.Services.AddKeyedTransient<IReportExporter, PdfExporter>("pdf");
builder.Services.AddKeyedTransient<IReportExporter, CsvExporter>("csv");
builder.Services.AddSingleton<IReportExporterFactory, ReportExporterFactory>();

// Фабрика инкапсулирует выбор и валидацию формата (соблюдает OCP из SOLID):
public interface IReportExporterFactory
{
    IReportExporter Create(string format);
}

public sealed class ReportExporterFactory(IServiceProvider sp) : IReportExporterFactory
{
    public IReportExporter Create(string format) =>
        sp.GetKeyedService<IReportExporter>(format.ToLowerInvariant())
        ?? throw new ArgumentException($"Неподдерживаемый формат экспорта: {format}");
}
```

**Abstract Factory** — когда нужно создавать не один объект, а **согласованное семейство** объектов (например, `IDbProviderFactory` отдаёт совместимые друг с другом `DbConnection`, `DbCommand` и `DbParameter` для PostgreSQL или MS SQL).

## 2. Builder (Строитель)

**Когда нужен:** пошаговая сборка сложного объекта с множеством опциональных настроек и инвариантов. В .NET он повсюду: `WebApplicationBuilder`, `StringBuilder`, `UriBuilder`, `DbContextOptionsBuilder`, `PostgreSqlBuilder` в [[testing-xunit-testcontainers|Testcontainers]].

### Когда Builder НЕ нужен в современном C#
Для обычных DTO с 5–8 полями не пишите громоздкий `UserBuilder` — в C# 11+ есть `required` + `init` (см. [[kiss-yagni-dry|KISS]]):

```csharp
// Просто и гарантированно проверено компилятором:
var options = new RetryPolicyOptions
{
    MaxAttempts = 3,
    BaseDelay = TimeSpan.FromMilliseconds(200)
};
```

### Где собственный Builder реально полезен: **Test Data Builder** в юнит-тестах!
Чтобы не копировать `new Order(Guid.NewGuid(), 1, "a@b.ru", ..., 0m, false)` в 50 тестах, делают компактный билдер с разумными дефолтами:

```csharp
public sealed class OrderTestBuilder
{
    private Guid _id = Guid.CreateVersion7();
    private OrderStatus _status = OrderStatus.Pending;
    private decimal _total = 1000m;

    public OrderTestBuilder WithStatus(OrderStatus status) { _status = status; return this; }
    public OrderTestBuilder WithTotal(decimal total) { _total = total; return this; }
    public Order Build() => new() { Id = _id, Status = _status, Total = _total };
}

// В тесте сразу видно, ЧТО именно важно для данного сценария:
var order = new OrderTestBuilder().WithStatus(OrderStatus.Paid).WithTotal(5000m).Build();
```

## 3. Singleton — только через DI, а не через `static Instance`

Классический GoF Singleton (`public static MyCache Instance { get; } = new();`) в ASP.NET Core — **антипаттерн**:
- Скрывает зависимости (не видно в конструкторе, от чего зависит класс).
- Ломает параллельный запуск [[testing-xunit-testcontainers|xUnit-тестов]] (общее глобальное состояние между тестами!).
- Не управляет временем жизни (`Dispose()` при остановке хоста).

**Современный вариант в .NET:** обычный класс + регистрация `builder.Services.AddSingleton<IMyService, MyService>()` (учитывая правила потокобезопасности и отсутствие [[di-lifetimes-captive-dependency|Captive Dependency]]!).

## 4. Prototype (Прототип)

**Идея:** создание нового объекта копированием существующего эталона с частичным изменением полей.
В C# для неизменяемых моделей это встроено прямо в язык через **`record` + оператор `with`**:

```csharp
public sealed record HttpClientConfig(string BaseUrl, TimeSpan Timeout, int Retries);

var baseConfig = new HttpClientConfig("https://api.internal", TimeSpan.FromSeconds(5), Retries: 3);
// Копируем прототип, меняя только Timeout:
var fastConfig = baseConfig with { Timeout = TimeSpan.FromSeconds(1) };
```

## Частые ошибки

> [!warning] На чём обжигаются с порождающими паттернами
> 1. **Поверхностное копирование (Shallow Copy) в `record with`:** если внутри `record` лежит мутабельный `List<Item>`, то `var copy = orig with { Name = "B" }` скопирует **ссылку на тот же `List`**! Изменение списка в копии испортит оригинал. Храните в `record` `ImmutableArray<T>` / `IReadOnlyList<T>` или делайте явное копирование коллекции.
> 2. **Service Locator вместо фабрики:** не инжектите `IServiceProvider` прямо в бизнес-сервисы ради скрытого вызова `GetRequiredService<T>()` — прячьте `IServiceProvider` только внутри узкой фабрики на границе композиции (Composition Root).
> 3. **Статический `DateTime.UtcNow` / `Guid` внутри бизнес-классов вместо DI (`TimeProvider`):** усложняет тестирование (см. [[testing-xunit-testcontainers|xUnit и TimeProvider]]).

## Практическое задание

> [!practice] Задача
> В фоновом `Singleton`-сервисе нужно по требованию отправлять запросы в PostgreSQL через `AppDbContext` (`Scoped`) и выбирать один из трёх парсеров входящих файлов (`xml`, `json`, `csv`) по расширению файла. Какие порождающие механизмы .NET здесь оптимальны и почему нельзя внедрить `AppDbContext` в конструктор сервиса напрямую?

<details>
<summary>Показать разбор и решение</summary>

1. Напрямую внедрять `AppDbContext` (`Scoped`) в `Singleton` нельзя — это [[di-lifetimes-captive-dependency|Captive Dependency]] (один экземпляр контекста станет общим для всех потоков, накопит [[ef-core-change-tracker|Change Tracker]] и упадёт при параллельных запросах).
2. **Для `DbContext`:** внедрить фабрику **`IDbContextFactory<AppDbContext>`** (регистрируется через `AddDbContextFactory<AppDbContext>(...)`) и создавать короткий `await using var db = await _dbFactory.CreateDbContextAsync(ct);` на каждый файл.
3. **Для парсеров (`xml`, `json`, `csv`):** зарегистрировать реализации через `AddKeyedSingleton<IFileParser, ...>(ext)` и обернуть выбор в узкую фабрику `IFileParserFactory.GetParser(string extension)`.
</details>

**См. также:** [[patterns-structural-dotnet|Структурные паттерны]], [[patterns-behavioral-dotnet|Поведенческие паттерны]], [[solid-principles-dotnet|SOLID]], [[di-lifetimes-captive-dependency|DI Lifetimes]].
