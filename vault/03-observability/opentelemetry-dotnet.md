---
title: "OpenTelemetry + Serilog в .NET: Logs, Metrics, Traces и Correlation"
short_title: "OpenTelemetry и Serilog"
section: "03-observability"
order: 1
level: "Middle+"
read_time: "7 мин"
logos: ["opentelemetry", "dotnet"]
tags: ["opentelemetry", "serilog", "logging", "tracing", "observability"]
summary: "Три столпа наблюдаемости, единый стандарт OpenTelemetry в .NET 8–10, структурированное логирование без кардинальности и сквозной TraceId."
---

> [!problem] Боль в продакшене
> Пользователь нажал «Оплатить» в Blazor-приложении, запрос прошёл через `Gateway → Orders.API → RabbitMQ → Payments.API → PostgreSQL` и через 8 секунд упал с `500`. В логах 4 разных микросервисов — сотни тысяч строк в минуту. Ты смотришь в консоль и **не можешь понять**, какие именно 12 строк относятся к этому одному запросу и на каком именно шаге потерялись 7.5 секунд.

## Три столпа Observability (Наблюдаемости)

1. **Metrics (Метрики):** агрегированные числа во времени (`RPS`, `Errors`, `Latency P99`, `GC Pause`). Дешёвые в хранении → отвечают на вопрос **«ЧТО сломалось и КОГДА?»** (см. [[prometheus-grafana|Prometheus и Grafana]]).
2. **Traces (Трейсы):** дерево спанов (`Span` / в .NET это `System.Diagnostics.Activity`) одного запроса сквозь HTTP, SQL и брокеры. Отвечают на вопрос **«ГДЕ именно тормозит и в каком сервисе?»**.
3. **Logs (Логи):** детальные дискретные события с полями (`OrderId`, `ErrorCode`, `StackTrace`). Дорогие в хранении → отвечают на вопрос **«ПОЧЕМУ сломалось?»** (см. [[loki-vs-elasticsearch|Loki vs Elasticsearch]]).

Склеивает все три столпа стандарт **W3C Trace Context** (`traceparent` HTTP-заголовок / AMQP header) и единый **`TraceId`**, который автоматически попадает в логи, трейсы и exemplars метрик!

## OpenTelemetry в .NET: встроен в платформу!

Большой плюс .NET: `Activity` (трейсы) и `System.Diagnostics.Metrics.Meter` (метрики) встроены прямо в BCL без сторонних зависимостей! В .NET 8/9/10 ASP.NET Core, `HttpClient` и `Runtime` (GC, ThreadPool, Kestrel) **уже публикуют стандартные OTel-метрики из коробки**.

```csharp
// Program.cs — единая настройка Metrics + Traces через OTLP (в OTel Collector)
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("orders-api", serviceVersion: "1.4.0"))
    .WithTracing(t => t
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddEntityFrameworkCoreInstrumentation()
        .AddSource("Orders.Domain") // наши кастомные ActivitySource
        .AddOtlpExporter())         // шлёт по gRPC на OTEL_EXPORTER_OTLP_ENDPOINT
    .WithMetrics(m => m
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddRuntimeInstrumentation()
        .AddMeter("Orders.Metrics")
        .AddOtlpExporter());
```

## Структурированное логирование (Serilog + `LoggerMessage`)

**Главное правило:** никогда не используйте строковую интерполяцию `$"..."` в логах!

```csharp
// ПЛОХО: теряется шаблон сообщения, аллоцируется строка даже при выключенном Debug!
logger.LogInformation($"Order {orderId} paid for {amount}");

// ХОРОШО: structured logging — в JSON попадают отдельные поля OrderId и Amount
logger.LogInformation("Order {OrderId} paid for {Amount}", orderId, amount);

// ИДЕАЛЬНО (Zero-Allocation для горячих путей): Source-Generated LoggerMessage!
public static partial class OrderLogs
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Order {OrderId} paid for {Amount}")]
    public static partial void OrderPaid(this ILogger logger, Guid orderId, decimal amount);
}
```

### Serilog в контейнерах (Docker / OpenShift)
В Kubernetes/OpenShift приложение **не должно писать логи в файлы на диск** (см. [[openshift-kubernetes|OpenShift]]). Правило 12-Factor App: пишем структурированный **JSON в `stdout`** (`CompactJsonFormatter` / `RenderedCompactJsonFormatter`), а агент на ноде (Promtail / Fluent Bit / OTel Collector) сам забирает их и отправляет в Loki или Elasticsearch.

```csharp
Log.Logger = new LoggerConfiguration()
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Service", "orders-api")
    .WriteTo.Console(new CompactJsonFormatter())
    .CreateLogger();
```

## Кастомный `ActivitySource` (когда нужен свой Span)

```csharp
public static class Diagnostics
{
    public static readonly ActivitySource Source = new("Orders.Domain");
}

using var activity = Diagnostics.Source.StartActivity("CalculateDiscounts");
activity?.SetTag("customer.tier", customer.Tier);
// ... бизнес-логика; при Dispose() span закроется и запишет длительность!
```

> [!warning] Грабли в продакшене
> 1. **Логирование PII / секретов:** никогда не логируйте `Authorization`, пароли, номера карт и полные JWT-токены (см. [[auth-oidc-bff|OAuth/OIDC]]).
> 2. **Разрыв трейса в [[rabbitmq-architecture|RabbitMQ]] / [[transactional-outbox|Outbox]]:** HTTP-трейсы передаются сами (`HttpClient` добавляет `traceparent`), а при записи в таблицу `outbox_messages` контекст теряется! Сохраняйте `Activity.Current?.Id` в колонку `trace_parent` таблицы Outbox и восстанавливайте `ActivityContext.Parse(traceParent, null)` в воркере — получите сквозной трейс от HTTP до консьюмера!

**См. также:** [[otel-collector-sampling-tempo|OpenTelemetry Collector, Tail Sampling и Tempo]], [[loki-vs-elasticsearch|Loki vs Elasticsearch]], [[prometheus-grafana|Prometheus и Grafana]].

## Практическое задание

> [!practice] Задача (инфраструктура OTel Collector + Grafana + Loki + Prometheus лежит в `infra/03-observability/`)
> В коде сервиса 10 000 раз в секунду вызывается:
> ```csharp
> _logger.LogDebug("Cache miss for key {Key}, items: {Count}", key, items.Count);
> ```
> Уровень логирования в проде выставлен в `Information` (то есть `Debug` отключён). Почему этот вызов всё равно создаёт заметную нагрузку на [[dotnet-memory-gc|GC]] и как это исправить?

<details>
<summary>Показать разбор и решение</summary>

Потому что метод `LogDebug(string, params object?[] args)` принимает `params object[]`:
1. `items.Count` (`int`, value type) подвергается **Boxing** в объект в куче!
2. На каждый вызов аллоцируется массив `object[2]` — и всё это происходит **ДО** проверки `IsEnabled(LogLevel.Debug)` внутри `LogDebug`!

**Решение:** использовать `[LoggerMessage]` (source generator в .NET 6–10) — он генерирует быструю проверку `if (logger.IsEnabled(LogLevel.Debug))` и строго типизированные параметры без boxing и без `params object[]`.
</details>
