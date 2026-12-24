---
title: "Архитектура .NET-приложений: Clean Architecture vs Vertical Slice vs Modular Monolith"
short_title: "Clean vs VSA vs ModMonolith"
section: "09-architecture"
order: 1
level: "Senior"
read_time: "7 мин"
logos: ["dotnet", "csharp"]
tags: ["architecture", "clean-architecture", "vsa", "modular-monolith", "cqrs", "ddd"]
summary: "Как перестать пробрасывать одно поле через 6 слоёв-прокси, в чём сила Vertical Slice Architecture и почему Modular Monolith бьёт микросервисы на старте."
---

> [!problem] Боль в продакшене
> Бизнес попросил добавить одно поле `PromoCode` в создание заказа. В проекте «классическая» слоистая / Clean Architecture: приходится править `CreateOrderRequest`, `CreateOrderCommand`, `OrderDto`, `IOrderRepository`, `OrderRepository`, `OrderEntity`, `AutoMapperProfile` и `OrderController` — **8 файлов в 4 разных проектах** ради одного поля! А в соседней компании команда из 5 человек сразу напилила 14 микросервисов и теперь тратит 70% времени на [[transactional-outbox|Outbox]], распределённые баги, контракты и [[azure-pipelines-yaml|пайплайны]].

## 1. Clean / Onion Architecture — когда работает, а когда душит

**Идея:** зависимости направлены строго внутрь — к `Domain` (бизнес-правилам), без ссылок на EF Core, ASP.NET или RabbitMQ.
- **Плюсы:** отлично защищает сложное доменное ядро (банкинг, биллинг, страховые расчёты), легко писать чистые Unit-тесты на домен.
- **Типичная болезнь (Overengineering):**
  - Бессмысленные обёртки `IRepository<T>` поверх `DbContext` (а `DbContext` + `DbSet<T>` — это **уже** Unit of Work и Repository!), которые отрезают мощь [[ef-core-query-optimization|EF Core проекций и SplitQuery]]!
  - Слой `Application` превращается в тупую перекладку DTO в DTO.

## 2. Vertical Slice Architecture (VSA) — группируем по фичам, а не по слоям

Вместо горизонтальных папок `Controllers/`, `Services/`, `Repositories/` код режется **вертикальными ломтями (фичами)**: `Features/Orders/CreateOrder.cs`, `Features/Orders/GetOrderHistory.cs`.

Каждый ломтик самодостаточен и **сам выбирает оптимальный инструмент**:
- В `CreateOrder` (сложная запись) — богатая доменная модель + EF Core + [[transactional-outbox|Outbox]].
- В `GetOrderHistory` (быстрое чтение) — 15 строк на [[dapper-vs-ef-core|Dapper]] прямо в SQL, без единого маппера и без репозитория!

```csharp
// Features/Orders/GetOrderSummary.cs — вся фича в ОДНОМ файле!
public static class GetOrderSummary
{
    public record Response(Guid Id, decimal Total, string Status);

    public static void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapGet("/api/orders/{id:guid}", HandleAsync);

    private static async Task<IResult> HandleAsync(Guid id, AppDbContext db, CancellationToken ct)
    {
        var dto = await db.Orders
            .AsNoTracking()
            .Where(o => o.Id == id)
            .Select(o => new Response(o.Id, o.Total, o.Status.ToString()))
            .FirstOrDefaultAsync(ct);

        return dto is null ? Results.NotFound() : Results.Ok(dto);
    }
}
```

**Главный плюс VSA:** чтобы понять или поменять фичу, ты открываешь **1–2 файла рядом**, а не скачешь по всему Solution! Это также в разы упрощает работу [[ai-agents-best-practices|AI-агентов]] с кодовой базой.

## 3. Modular Monolith vs Микросервисы

Микросервисы — это **организационный паттерн** (когда над системой работают 30+ человек и команды мешают друг другу релизиться), а **НЕ** бесплатный способ сделать код «чистым».

**Modular Monolith** (один деплоймент, но строгие границы модулей `Catalog`, `Orders`, `Billing`):
- **Своя схема в PostgreSQL / MS SQL** для каждого модуля (`orders.*`, `billing.*`) — запрещены `JOIN` в чужую схему!
- Общение между модулями — только через публичные контракты (`Module.Contracts`) или локальную шину событий (+ [[transactional-outbox|Outbox]]).
- В тестах (например, через **NetArchTest**) проверяется, что `Orders` не ссылается на `Billing.Infrastructure`!
- **Бонус:** когда модуль `Billing` реально упрётся в нагрузку или под него наймут отдельную команду — вынести его в отдельный микросервис можно за 1–2 дня, потому что границы и контракты уже готовы!

| Критерий | Классический Clean | Vertical Slice (VSA) | Микросервисы |
| :--- | :--- | :--- | :--- |
| **Скорость добавления CRUD/фич** | Средняя / медленная | **Максимальная** | Медленная (сети, контракты, деплой) |
| **Локальность кода** | Размазана по 4 проектам | **Всё в одной папке/файле** | Разные репозитории |
| **Сложность инфраструктуры** | Низкая | Низкая | **Высокая** (брокеры, [[opentelemetry-dotnet|трейсинг]], [[openshift-kubernetes|OpenShift]]) |
| **Идеальный выбор по умолчанию** | Сложный Core Domain | **85% современных .NET Web API** (внутри Modular Monolith!) | Крупные команды / разный профиль масштабирования |

> [!tip] CQRS без боли
> Тебе **не нужны** две разные базы данных и Event Sourcing, чтобы применять CQRS! Достаточно в каждом вертикальном слайсе разделить **Command** (меняет состояние через EF Core + доменные проверки) и **Query** (читает напрямую через `AsNoTracking().Select(...)` или Dapper). И не тащи `MediatR` по привычке, если хватает обычного DI и Minimal APIs — добавляй пайплайн-посредник только когда реально нужны общие `PipelineBehavior` (валидация, транзакции, аудит).

## Практическое задание

> [!practice] Задача
> Команда из 4 разработчиков начинает новый B2B-портал (каталог, заказы, склад, уведомления). Один разработчик предлагает сразу сделать 4 микросервиса + Kafka + Kubernetes. Другой — один большой проект без границ, где всё джойнится со всем. Предложи золотую середину и назови 3 конкретных правила, которые ты зафиксируешь с первого дня.

<details>
<summary>Показать разбор и решение</summary>

**Золотая середина — Modular Monolith с Vertical Slices внутри каждого модуля:**
1. **Изоляция данных на уровне схем БД:** у каждого модуля своя схема (`catalog`, `orders`, `inventory`) и свой `DbContext` — никаких `JOIN` между таблицами чужих модулей!
2. **Общение через контракты и события:** модули не лезут в `Internal`/`Infrastructure` друг друга (проверяется автоматическим архитектурным тестом в [[testing-xunit-testcontainers|xUnit]]).
3. **Единый деплой и простая отладка:** один процесс .NET 10, одна БД на старте, но с возможностью безболезненно выпилить любой модуль в отдельный контейнер/сервис, когда бизнес реально вырастет.
</details>

**См. также:** [[solid-principles-dotnet|Принципы SOLID]], [[kiss-yagni-dry|KISS, YAGNI и DRY]], [[patterns-structural-dotnet|Структурные паттерны]], [[patterns-behavioral-dotnet|Поведенческие паттерны]].
