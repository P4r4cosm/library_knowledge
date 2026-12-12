---
title: ".NET Aspire: локальный оркестратор сервисов, БД, брокеров и телеметрии на C#"
short_title: ".NET Aspire для локалки"
section: "07-devops"
order: 4
level: "Middle+"
read_time: "6 мин"
logos: ["dotnet", "docker", "opentelemetry", "postgresql"]
tags: ["aspire", "dotnet", "docker", "opentelemetry", "devex", "orchestration"]
summary: "Как .NET Aspire заменяет ручные docker-compose, прописывание портов и конфиги Grafana одной кнопкой F5 в IDE — с готовым Dashboard трейсов, логов и метрик."
---

> [!problem] Боль в продакшене (и в ежедневной разработке)
> В проекте 4 микросервиса, [[blazor-render-modes|Blazor]]-фронтенд, PostgreSQL, Redis и RabbitMQ. Новый разработчик приходит в команду и полдня мучается: в одном файле забыл поднять `docker-compose`, в другом разъехались порты `5001`/`5002`, в третьем не совпадает пароль в `appsettings.Development.json`, а посмотреть сквозные трейсы [[opentelemetry-dotnet|OpenTelemetry]] локально вообще нереально без отдельного стека Grafana!

## Что такое `.NET Aspire` (и чем он НЕ является)

**ВАЖНО:** `.NET Aspire` — это **НЕ** замена Kubernetes/OpenShift в продакшене и не облачная привязка к Azure!
Это **локальный оркестратор разработки (DevEx) + набор готовых ServiceDefaults + шикарный локальный OpenTelemetry Dashboard**, написанный на **обычном C#**!

Вы нажимаете **F5** (или `dotnet run --project AppHost`), и Aspire сам:
1. Поднимает в Docker/Podman контейнеры **PostgreSQL, Redis, RabbitMQ, Kafka** со случайными свободными портами (никаких конфликтов портов!).
2. Запускает все твои `.NET`-сервисы и **автоматически прокидывает** им правильные `ConnectionStrings`, URL соседей (**Service Discovery**) и `OTEL_EXPORTER_OTLP_ENDPOINT`!
3. Открывает в браузере **Aspire Dashboard** — мгновенные логи, распределённые трейсы (водопад HTTP → SQL → RabbitMQ!) и графики метрик без поднятия тяжеловесных Prometheus/Loki/Tempo!

## Как это выглядит в коде (`AppHost/Program.cs` — всего 20 строк!)

```csharp
var builder = DistributedApplication.CreateBuilder(args);

// 1. Инфраструктура (поднимется в Docker с сохранением данных между запусками!)
var postgres = builder.AddPostgres("postgres")
    .WithDataVolume()
    .WithPgAdmin()
    .AddDatabase("shopdb");

var redis = builder.AddRedis("cache");
var rabbit = builder.AddRabbitMQ("messaging").WithManagementPlugin();

// 2. Твои сервисы — Aspire сам свяжет строки подключения и Service Discovery!
var api = builder.AddProject<Projects.Orders_Api>("orders-api")
    .WithReference(postgres)
    .WithReference(redis)
    .WithReference(rabbit)
    .WaitFor(postgres) // ждёт прохождения HealthCheck Postgres до старта API!
    .WaitFor(rabbit);

builder.AddProject<Projects.Shop_Blazor>("web-frontend")
    .WithExternalHttpEndpoints()
    .WithReference(api)
    .WaitFor(api);

builder.Build().Run();
```

А в самом `Orders.Api/Program.cs` вместо ручных адресов `https://localhost:7123` используются логические имена:
```csharp
builder.AddServiceDefaults(); // В 1 строчку подключает OpenTelemetry, HealthChecks, Polly v8 Resilience и Service Discovery!
builder.AddNpgsqlDbContext<ShopDbContext>("shopdb");
builder.AddRedisDistributedCache("cache");

// HttpClient сам найдёт реальный порт сервиса "orders-api"!
builder.Services.AddHttpClient<OrdersClient>(c => c.BaseAddress = new Uri("https+http://orders-api"));
```

## Что идёт в `ServiceDefaults` (даже если вы деплоите в OpenShift!)

Проект `ServiceDefaults` — это обычный C#-код в твоём решении, который работает **и локально в Aspire, и в продакшене в [[openshift-kubernetes|OpenShift]]**:
- Подключает [[opentelemetry-dotnet|OpenTelemetry]] (ASP.NET, HttpClient, Runtime, OTLP экспортёр).
- Подключает [[httpclient-resilience|StandardResilienceHandler (Polly v8)]] по умолчанию ко всем `HttpClient`.
- Регистрирует правильные эндпоинты `/health` и `/alive` для Kubernetes/OpenShift Probes!

## Aspire vs `docker-compose.yml` — что выбрать?

| Критерий | `docker-compose.yml` (как в `infra/`) | `.NET Aspire` |
| :--- | :--- | :--- |
| **Зависимость от .NET** | Универсальный (подходит для любого стека) | Идеален для .NET-команд (хотя умеет запускать и Angular/Node/Python/Go!) |
| **Отладка C# по F5 с брейкпоинтами** | Неудобно (либо руками запускать API вне Docker) | **Из коробки!** Все сервисы сразу под отладчиком IDE |
| **Локальные трейсы + логи + метрики** | Нужно поднимать Grafana + Loki + Prometheus + Tempo | **Встроенный Aspire Dashboard** (50 МБ RAM, старт за 1 сек!) |
| **Генерация манифестов для K8s/OpenShift** | Руками (или Kompose) | Есть утилита `aspirate` / встроенные publisher-ы для генерации K8s/Compose YAML |

> [!tip] Лайфхак: Aspire Dashboard можно запустить отдельно БЕЗ Aspire!
> Даже в обычном проекте с `docker-compose.yml` можно поднять один контейнер `mcr.microsoft.com/dotnet/aspire-dashboard:latest` (порты `18888` для UI и `18889` для OTLP) — и получить лучший локальный просмотрщик OpenTelemetry-трейсов и логов за 3 секунды!

## Практическое задание

> [!practice] Задача
> У команды уже есть рабочие манифесты OpenShift ([[helm-kustomize-configs|Helm/Kustomize]]) для продакшена, и тимлид скептически спрашивает: *«Зачем нам `.NET Aspire`, если в проде у нас всё равно корпоративный OpenShift, а не Azure?»*. Какие 3 конкретных аргумента ты приведёшь?

<details>
<summary>Показать разбор и решение</summary>

1. **Aspire не меняет прод-деплой:** `AppHost` используется только для локального запуска и интеграционных тестов (`Aspire.Hosting.Testing`); в OpenShift едут те же самые Docker-образы и Helm/Kustomize-манифесты.
2. **Онбординг за 2 минуты (`git clone` + `F5`):** один C#-файл поднимает Postgres, RabbitMQ, Redis, 5 микросервисов и Angular/Blazor с авто-связыванием портов и `WaitFor` healthchecks.
3. **Встроенная наблюдаемость при разработке:** каждый разработчик локально видит реальные SQL-запросы, N+1 проблемы (см. [[ef-core-query-optimization|EF Core]]) и сквозные трейсы между сервисами в Aspire Dashboard **до того**, как код попадёт на стенд!
</details>
