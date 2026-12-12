---
title: "Тестирование бэкенда: Unit vs Integration, xUnit, WebApplicationFactory и Testcontainers"
short_title: "xUnit и Testcontainers"
section: "08-testing"
order: 1
level: "Middle+"
read_time: "7 мин"
logos: ["xunit", "dotnet", "docker", "postgresql"]
tags: ["testing", "xunit", "integration-tests", "testcontainers", "aspnet-core"]
summary: "Почему мокать EF Core и использовать InMemoryDatabase — плохая идея, как устроен xUnit и как гонять честные интеграционные тесты с Testcontainers."
---

> [!problem] Боль в продакшене
> В проекте 400 зелёных Unit-тестов с `Moq` и `EF Core InMemoryDatabase`. После выкатки на прод эндпоинт падает с ошибкой PostgreSQL: `InMemory` не знает про `UNIQUE`-индексы, `FOREIGN KEY`, транзакции, `FOR UPDATE SKIP LOCKED` и сырой SQL в [[dapper-vs-ef-core|Dapper]]! Вы тестировали не свой код, а свои собственные моки.

## Здоровая стратегия тестирования для .NET Web API

- **Unit-тесты (быстрые, 0 I/O):** тестируем **сложную чистую бизнес-логику** (расчёт скидок, переходы статусов, парсинг `Span<T>`, доменные инварианты, валидаторы). Без базы, без HTTP, без десятка моков.
- **Интеграционные тесты (`WebApplicationFactory` + `Testcontainers`):** поднимаем **настоящий** ASP.NET Core пайплайн в памяти + **настоящий PostgreSQL / MS SQL / RabbitMQ** в временном [[docker-for-dotnet|Docker-контейнере]]! Один такой тест заменяет 15 хрупких мок-тестов: проверяет роутинг, DI, сериализацию, [[ef-core-change-tracker|EF Core]], реальный SQL, индексы и миграции!

## Шпаргалка по xUnit (современный стандарт в .NET)

- **`[Fact]`** — одиночный тест.
- **`[Theory]` + `[InlineData(...)]` / `[MemberData(...)]`** — параметризованный тест (проверяем граничные случаи без копипасты).
- **Изоляция:** xUnit создаёт **новый экземпляр тестового класса на каждый тест** (в отличие от NUnit!).
- **Общие тяжёлые ресурсы (контейнер Postgres, `WebApplicationFactory`):** используйте **`IClassFixture<T>`** (1 раз на класс) или **`[CollectionDefinition]` + `ICollectionFixture<T>`** (1 контейнер на **всю тестовую сборку** — запускается 1 раз за 2 секунды, а не 50 раз!) + `IAsyncLifetime` (`InitializeAsync` / `DisposeAsync`).

```csharp
// Реальная интеграционная фикстура с Testcontainers.PostgreSql
public sealed class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    public async Task InitializeAsync() => await _postgres.StartAsync();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Подменяем только строку подключения на временный Postgres в Docker!
        builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
    }

    public new async Task DisposeAsync() => await _postgres.DisposeAsync();
}

public sealed class OrdersEndpointTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task CreateOrder_PersistsToRealPostgres_AndReturns201()
    {
        var client = fixture.CreateClient();
        var response = await client.PostAsJsonAsync("/api/orders", new { CustomerId = 1, Total = 2500m });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }
}
```

## Как очищать БД между интеграционными тестами (чтобы тесты не дрались!)

Три проверенных варианта:
1. **Библиотека `Respawn`:** мгновенно (за 5–15 мс) чистит все таблицы в правильном порядке FK, не трогая схему миграций.
2. **Уникальные данные на каждый тест** (`Guid.CreateVersion7()`, уникальный `TenantId`/`Email`) — тесты вообще можно гонять **параллельно**, не очищая таблицы!
3. **Заворачивать тест в откатываемую транзакцию** — работает для простых сервисов, но ломается, если тестируемый код сам открывает вложенную транзакцию или ходит через `HttpClient`.

> [!warning] Грабли тестирования в .NET
> 1. **Не тестируйте `DbContext` через `UseInMemoryDatabase`!** Даже сама Microsoft в официальной документации прямо пишет: *«InMemory provider is not a relational database»*. Если нет Docker в CI, для простых тестов лучше `SQLite in-memory` (он хотя бы реляционный), но золотой стандарт — **Testcontainers**!
> 2. **Не завязывайте Unit-тесты на `DateTime.UtcNow`:** инжектируйте встроенную абстракцию **`TimeProvider`** (.NET 8–10) и в тестах подсовывайте **`FakeTimeProvider`** из пакета `Microsoft.Extensions.TimeProvider.Testing` — сможете мгновенно «перематывать» время на 30 дней вперёд без `Thread.Sleep`!
> 3. **Хрупкие тесты на `Verify(x => x.SaveChangesAsync(), Times.Once)`:** проверяйте **наблюдаемый результат** (что вернулось / что записалось в БД), а не внутренние шаги реализации — иначе любой рефакторинг сломает 100 тестов.

## Практическое задание

> [!practice] Задача (запусти рабочие xUnit-тесты в `examples/04-TestingXunitAndBunit` командой `dotnet test`)
> У тебя в классе `DiscountCalculator` скидка зависит от текущего дня недели (`DateTime.UtcNow.DayOfWeek == DayOfWeek.Friday`). Почему Unit-тесты для этого класса будут зелёными с понедельника по четверг и внезапно покраснеют в пятницу в [[azure-pipelines-yaml|Azure Pipelines]]? Как исправить на современном .NET 8–10?

<details>
<summary>Показать разбор и решение</summary>

Потому что метод читает глобальное системное время `DateTime.UtcNow` напрямую — тест становится недетерминированным (flaky).

**Решение в .NET 8–10:** внедрить в `DiscountCalculator` встроенный **`TimeProvider`** (в проде `builder.Services.AddSingleton(TimeProvider.System)`):
```csharp
public sealed class DiscountCalculator(TimeProvider time)
{
    public decimal GetDiscount() =>
        time.GetUtcNow().DayOfWeek == DayOfWeek.Friday ? 0.15m : 0.0m;
}
```
А в тесте передавать детерминированный `FakeTimeProvider` с фиксированной пятницей и фиксированным понедельником!
</details>

**См. также:** [[blazor-bunit-testing|bUnit тесты Blazor]], [[docker-for-dotnet|Docker]], [[azure-pipelines-yaml|Запуск тестов в Azure Pipelines]].
