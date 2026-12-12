---
title: "OpenTelemetry Collector, Head vs Tail Sampling и распределённый трейсинг (Tempo / Jaeger)"
short_title: "OTel Collector и Sampling"
section: "03-observability"
order: 4
level: "Senior"
read_time: "6 мин"
logos: ["opentelemetry", "grafana", "prometheus"]
tags: ["opentelemetry", "tracing", "sampling", "tempo", "jaeger", "observability"]
summary: "Зачем ставить OpenTelemetry Collector между .NET и Grafana/Prometheus, как не разориться на хранении трейсов через Tail Sampling и как работают Exemplars."
---

> [!problem] Боль в продакшене
> Включили [[opentelemetry-dotnet|OpenTelemetry]] трейсинг на 10 микросервисах с нагрузкой 2000 RPS (по 10 спанов на запрос = **20 000 спанов/сек**!). За 3 дня хранилище трейсов раздулось на терабайт, а когда уменьшили сэмплинг до `1%` в самих .NET-сервисах (Head Sampling) — при реальном инциденте с редкой ошибкой `500` **99% ошибочных трейсов просто выкинулись** и не попали в Grafana!

## Зачем нужен OpenTelemetry Collector (а не слать напрямую из .NET в базы)

Вместо того чтобы каждый .NET-сервис знал адреса и форматы Prometheus, Loki, Tempo и Elasticsearch, все сервисы шлют единый протокол **OTLP** (`gRPC :4317`) в **OpenTelemetry Collector** (см. готовый конфиг в `infra/03-observability/otel-collector.yaml`):

```text
[.NET API #1] ──┐                    ┌──► Prometheus (Metrics)
[.NET API #2] ──┼─► OTel Collector ──┼──► Grafana Loki (Logs)
[Worker #3]   ──┘  (batch, PII mask, └──► Grafana Tempo / Jaeger (Traces)
                    tail sampling!)
```

**Четыре реальные выгоды Collector-а:**
1. **Развязка:** сменили Jaeger на Grafana Tempo — правите 3 строчки в Collector, не пересобирая 20 .NET-сервисов!
2. **Батчинг, сжатие и буферизация:** сервисы не тратят память и сокеты на ретраи, если мониторинг моргнул.
3. **Централизованная очистка PII:** процессор `attributes`/`redaction` вырезает заголовки `Authorization` и номера карт на лету.
4. **Tail-Based Sampling** (главная киллер-фича!).

## Head Sampling vs Tail Sampling — как сохранить 100% ошибок за 5% цены

| Механизм | Где принимается решение «сохранять ли трейс» | Плюсы | Минусы |
| :--- | :--- | :--- | :--- |
| **Head Sampling** (`TraceIdRatioBasedSampler(0.05)`) | В момент **входа** запроса (на API Gateway / первом сервисе) | 0 лишней памяти, минимальный трафик | Ещё не знает, упадёт ли запрос через 3 секунды! **Выкидывает 95% редких ошибок и тормозов!** |
| **Tail Sampling** (в OTel Collector) | В момент **завершения** всего распределённого трейса | Сохраняет **100% ошибок (`5xx`)**, **100% медленных запросов (`> 1s`)**, и только **1–5% обычных `200 OK`**! | Все спаны одного `TraceId` должны попасть на один экземпляр Collector-а (нужен load-balancing exporter по `TraceId` в кластере) + буфер RAM |

Пример конфигурации Tail Sampling в `otel-collector.yaml`:
```yaml
processors:
  tail_sampling:
    decision_wait: 10s # ждём 10с, пока долетят все спаны одного TraceId
    policies:
      - name: keep-all-errors
        type: status_code
        status_code: { status_codes: [ERROR] }
      - name: keep-slow-requests
        type: latency
        latency: { threshold_ms: 1000 }
      - name: sample-normal-traffic
        type: probabilistic
        probabilistic: { sampling_percentage: 2 }
```

## Графана-магия: Exemplars (прыжок с графика Prometheus прямо в трейс Tempo!)

В связке **Prometheus + Grafana Tempo + Loki** (стек LGTM):
- Метрика Histogram в [[prometheus-grafana|Prometheus]] сохраняет **Exemplar** — маленькую точку на графике P99 с прикреплённым **`TraceId`** конкретного медленного запроса!
- В Grafana ты видишь красный всплеск на графике P99 → наводишь курсор на точку → жмёшь **«Query with Tempo»** → мгновенно открывается водопад (waterfall) спанов: видно, что 1.9 сек из 2.0 сек съел конкретный SQL `SELECT` в PostgreSQL → один клик **«Logs for this span»** → открываются логи [[loki-vs-elasticsearch|Loki]] ровно этого `TraceId`!

Время расследования инцидента падает с 40 минут до **30 секунд**!

> [!warning] Две частые ошибки с трейсингом в .NET
> 1. **Трейсинг `/health/live`, `/health/ready` и `/metrics`:** пробы [[openshift-kubernetes|OpenShift]] и скрейпы Prometheus создают миллионы мусорных трейсов! Всегда фильтруйте их:
> ```csharp
> .AddAspNetCoreInstrumentation(opt =>
> {
>     opt.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health")
>                      && !ctx.Request.Path.StartsWithSegments("/metrics");
> })
> ```
> 2. **Таймаут `decision_wait` короче длинного фонового джоба:** если запрос длится 30 секунд, а `decision_wait: 5s`, Tail Sampler примет решение раньше, чем прилетит финальный спан с ошибкой.

## Практическое задание

> [!practice] Задача
> У тебя в OpenShift крутится 3 реплики `otel-collector` за обычным round-robin `Service` и включён `tail_sampling`. Разработчики жалуются, что в Grafana Tempo трейсы стали «разорванными» (у одного `TraceId` видно только `Orders.API`, но пропали спаны `Payments.API`, хотя они точно отправлялись). Почему это произошло?

<details>
<summary>Показать разбор и решение</summary>

Потому что при обычном round-robin спан `Orders.API` улетел в **Collector #1**, а спан `Payments.API` с тем же `TraceId` улетел в **Collector #2**! Каждый коллектор увидел только половинку трейса и принял независимое решение: один сохранил, второй отбросил (или сохранил кусок)!

**Решение:** двухуровневая схема (Gateway) с **`loadbalancingexporter`** (`routing_key: traceID`) перед пулом Tail-Sampling коллекторов — тогда все спаны с одним `TraceId` гарантированно попадают на один и тот же под коллектора!
</details>
