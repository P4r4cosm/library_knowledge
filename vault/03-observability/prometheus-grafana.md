---
title: "Prometheus, PromQL, RED/USE метрики и дашборды в Grafana"
short_title: "Prometheus и Grafana"
section: "03-observability"
order: 3
level: "Middle+"
read_time: "7 мин"
logos: ["prometheus", "grafana", "dotnet"]
tags: ["prometheus", "grafana", "promql", "metrics", "observability"]
summary: "Pull-модель Prometheus, 4 типа метрик, почему среднее время ответа врёт (P95/P99 Histogram), метод RED и рабочие PromQL-запросы."
---

> [!problem] Боль в продакшене
> Заказчик звонит и жалуется, что сайт «висит». Ты открываешь мониторинг, а там красивый график **«Среднее время ответа (Avg Latency) = 45 мс»** — вроде всё зелёное! Но на деле 95% запросов — быстрые `200 OK` за 5 мс из кэша, а 5% запросов оплаты висят по **10 секунд** и отваливаются по таймауту. Средняя температура по больнице полностью скрыла аварию.

## Как работает Prometheus

Prometheus — это **Time-Series Database (TSDB)** с **Pull-моделью** (обычно): он сам раз в `15s` ходит по HTTP на эндпоинт `/metrics` твоих сервисов (или в OpenTelemetry Collector) и скрейпит текстовые счётчики.

![Макет дашборда Grafana: RED-метрики Prometheus и логи Loki](../diagrams/grafana-ui.svg)

### Четыре типа метрик (и как их писать в .NET)

| Тип | Поведение | Пример в ASP.NET Core | В .NET `System.Diagnostics.Metrics` |
| :--- | :--- | :--- | :--- |
| **Counter** | Только растёт (сбрасывается в 0 при рестарте пода) | Всего HTTP-запросов, всего ошибок оплаты | `meter.CreateCounter<long>(...)` |
| **Gauge** | Идёт и вверх, и вниз (текущий снимок) | Активных SignalR-подключений, размер пула БД, RAM | `meter.CreateObservableGauge<int>(...)` |
| **Histogram** | Раскладывает наблюдения по корзинам (`le="0.1"`, `0.5`, `1.0`) | Время ответа API, длительность SQL-запросов | `meter.CreateHistogram<double>(...)` |
| **Summary** | Квантили на клиенте (нельзя агрегировать между подами!) | Почти не используют в кластерах | Предпочитайте **Histogram**! |

```csharp
// Кастомная бизнес-метрика в .NET 8-10 (без сторонних библиотек!)
public sealed class OrderMetrics
{
    private readonly Counter<long> _ordersCreated;
    private readonly Histogram<double> _checkoutDuration;

    public OrderMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create("Orders.Metrics");
        _ordersCreated = meter.CreateCounter<long>("orders_created_total");
        _checkoutDuration = meter.CreateHistogram<double>("orders_checkout_duration_seconds", "s");
    }

    public void RecordOrderCreated(string paymentMethod) =>
        _ordersCreated.Add(1, new KeyValuePair<string, object?>("method", paymentMethod));

    public void RecordCheckout(double seconds) => _checkoutDuration.Record(seconds);
}
```

## Что выводить на дашборд: методы RED и USE

Чтобы дашборд в Grafana помогал в инциденте, а не был «новогодней ёлкой», придерживайся двух стандартов:
- **RED (для микросервисов / API):**
  - **R**ate — запросов в секунду (RPS)
  - **E**rrors — доля ошибок (`5xx` / всего запросов)
  - **D**uration — **перцентили P50, P95, P99** времени ответа!
- **USE (для ресурсов: CPU, RAM, Диск, Connection Pool, ThreadPool):**
  - **U**tilization — % занятости
  - **S**aturation — длина очереди ожидания (например, `ThreadPool Queue Length` или ожидающие коннекты к PostgreSQL!)
  - **E**rrors — ошибки железа / OOMKilled / отказы пула

## 4 базовых PromQL-запроса, которые нужны каждый день

```promql
# 1. RPS по сервису (rate считает скорость роста Counter в секунду и сам учитывает рестарты подов!)
sum(rate(http_server_request_duration_seconds_count{service="orders-api"}[5m]))

# 2. Доля 5xx ошибок в процентах (Error Rate)
100 * sum(rate(http_server_request_duration_seconds_count{http_response_status_code=~"5.."}[5m]))
    / sum(rate(http_server_request_duration_seconds_count[5m]))

# 3. 99-й перцентиль (P99) времени ответа по всем репликам сервиса
histogram_quantile(0.99,
  sum by (le) (rate(http_server_request_duration_seconds_bucket{service="orders-api"}[5m]))
)

# 4. Аллокации .NET GC (байт/сек) — сразу видно, кто мусорит в памяти!
rate(dotnet_gc_heap_total_allocated_bytes_total[5m])
```

> [!warning] Грабли Prometheus в .NET
> 1. **High Cardinality Labels (как и в [[loki-vs-elasticsearch|Loki]]!):** никогда не добавляйте в теги метрики `userId`, `orderId` или сырой URL `/orders/12345` вместо шаблона `/orders/{id}`! Prometheus создаст миллион временных рядов и упадёт по памяти.
> 2. **Неправильные бакеты Histogram:** дефолтные границы корзин OTel (`0.005, 0.01, ..., 10s`) подходят для веб-API, но для быстрых операций кэша или долгих batch-джобов (60 сек) настройте свои `ExplicitBucketHistogramConfiguration`, иначе `P99` будет неточным.

## Практическое задание

> [!practice] Задача (подними стек мониторинга: `docker compose -f infra/03-observability/docker-compose.yml up -d` и открой Grafana на `http://localhost:3000`)
> У тебя есть 4 реплики `orders-api`. Коллега решил посчитать общий P95 по сервису через `avg(p95_per_pod)`. Почему усреднять перцентили математически **неверно**, и какая правильная формула в PromQL?

<details>
<summary>Показать разбор и решение</summary>

**Перцентили нельзя усреднять!** Представь, что на 3 подах был 1 запрос по 10 мс (`P95 = 10 мс`), а на 4-м — 1000 запросов по 2000 мс (`P95 = 2000 мс`). Среднее от перцентилей даст `(10+10+10+2000)/4 = 507 мс`, хотя реальный P95 системы — `2000 мс`!

**Правильный способ:** сначала суммировать корзины гистограмм всех подов с группировкой `by (le)`, и только потом брать `histogram_quantile`:
```promql
histogram_quantile(0.95, sum by (le) (rate(http_server_request_duration_seconds_bucket[5m])))
```
</details>

**См. также:** [[opentelemetry-dotnet|OpenTelemetry + Serilog]], [[loki-vs-elasticsearch|Loki vs Elasticsearch]], [[dotnet-memory-gc|Метрики GC в .NET]].
