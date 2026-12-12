---
title: "Сбор логов: Grafana Loki vs Elasticsearch (ELK / EFK)"
short_title: "Loki vs Elasticsearch"
section: "03-observability"
order: 2
level: "Middle+"
read_time: "6 мин"
logos: ["loki", "grafana", "elasticsearch"]
tags: ["loki", "elasticsearch", "elk", "logging", "observability"]
summary: "Фундаментальная разница между индексированием текста в Elasticsearch и индексированием меток в Loki, стоимость в проде и шпаргалка по LogQL."
---

> [!problem] Боль в продакшене
> Подняли классический кластер Elasticsearch + Kibana (ELK) на 20 микросервисов. Через месяц DevOps пришёл с круглыми глазами: Elasticsearch жрёт **64 ГБ RAM** и терабайты быстрых SSD под индексы, дороже чем сами бизнес-сервисы! В другом проекте переехали на **Grafana Loki**, и кто-то прописал в Labels поле `UserId` — и положил Loki из-за взрыва кардинальности.

## Главная идея: как они хранят и ищут логи

### Elasticsearch (ELK / EFK: Elasticsearch + Logstash/FluentBit + Kibana)
Elasticsearch строит **полнотекстовый обратный индекс (Inverted Index)** на **каждое слово и поле** JSON-лога (на базе Apache Lucene).
- **Плюс:** мгновенный поиск по любому произвольному слову или числовому диапазону за миллиарды строк + мощная аналитика и агрегации по логам в Kibana.
- **Минус:** индекс весит сопоставимо (а иногда больше!) самих сырых логов, требует много JVM RAM, сложный шардинг, ILM-политики и дорогое обслуживание.

### Grafana Loki («Как Prometheus, но для логов»)
Loki **НЕ индексирует текст логов вообще**! Он сжимает чанки сырых логов (gzip/snappy) и складывает их в дешёвое объектное хранилище (S3 / MinIO), а индексирует **ТОЛЬКО небольшой набор метаданных — Labels** (например: `app="orders-api"`, `env="prod"`, `namespace="shop"`).

Когда ты делаешь запрос в Loki:
1. Loki по индексу Labels находит нужные сжатые чанки за выбранный интервал времени.
2. Параллельно распаковывает их и **грепает** (`|= "timeout"`) на лету!

## Сравнение для выбора архитектуры

| Критерий | Grafana Loki | Elasticsearch (ELK/EFK) |
| :--- | :--- | :--- |
| **Что индексируется** | Только Labels (`app`, `env`, `pod`) | Весь текст и все JSON-поля |
| **Стоимость RAM / Диска** | В **5–10 раз дешевле** (хранит чанки в S3) | Очень прожорлив к RAM (JVM Heap) и SSD |
| **Поиск по произвольной строке за 30 дней** | Медленнее (надо распаковать чанки) | Очень быстро |
| **Связка с Prometheus & Grafana** | Нативная: один UI Grafana, общие Labels, прыжок метрика → лог | Отдельный UI (Kibana) или плагин в Grafana |
| **Бизнес-аналитика по логам / SIEM** | Слабее | Топ-инструмент |

## Главная смертельная ловушка Loki: High Cardinality Labels

> [!warning] Никогда не кладите в Loki Labels значения с миллионом вариантов!
> **ПЛОХИЕ Labels:** `user_id`, `trace_id`, `ip_address`, `order_id`, `http_path` с ID. Каждая уникальная комбинация Labels создаёт отдельный **Stream** (отдельный чанк в памяти). 100 000 юзеров = 100 000 микро-чанков → Loki умирает!
>
> **ПРАВИЛЬНЫЕ Labels (мало значений):** `cluster`, `namespace`, `app`, `env`, `level`.
> А `TraceId`, `OrderId` и `UserId` оставляйте **внутри JSON-тела лога** (см. [[opentelemetry-dotnet|Structured Logging]]) и парсите при поиске через `| json`!

## Шпаргалка по LogQL (язык запросов Loki)

```logql
# 1. Все ошибки сервиса orders-api с упоминанием таймаута
{app="orders-api", env="prod"} |= "timeout" != "healthcheck"

# 2. Парсим JSON от Serilog и фильтруем по конкретному TraceId или OrderId
{app="orders-api"} | json | TraceId="4bf92f3577b34da6"

# 3. Метрика прямо из логов: число ошибок 500 в секунду за 5 минут!
sum(rate({app="orders-api"} | json | Level="Error" [5m]))
```

А в **Elasticsearch (KQL в Kibana)** аналогичный запрос выглядит так:
```text
service.name: "orders-api" and log.level: "Error" and TraceId: "4bf92f3577b34da6"
```

## Практическое задание

> [!practice] Задача (запусти `infra/03-observability/docker-compose.yml` — там уже подняты Loki + Promtail + Grafana, и есть опциональный профиль `--profile elk` для Elasticsearch + Kibana!)
> Твоя команда настраивает сбор логов ASP.NET Core в Grafana Loki. Коллега предлагает добавить в Promtail-конфиг label `request_id` и `status_code`, чтобы «быстрее искать конкретный запрос». Что ты ответишь на код-ревью?

<details>
<summary>Показать разбор и решение</summary>

- **`request_id` (или `trace_id`) в Labels — категорически НЕТ!** Кардинальность стремится к бесконечности — это гарантированно убьёт инджестер Loki (создаст миллионы крошечных потоков). `TraceId` нужно оставлять в теле JSON и искать через `{app="..."} |= "4bf92f..." | json` (текстовый фильтр `|=` до `| json` работает очень быстро, отбрасывая 99.9% строк до парсинга!).
- **`status_code`** (или `status_class`: `2xx`/`4xx`/`5xx`) имеет ограниченную кардинальность, но даже его обычно достаточно оставить в JSON (а считать статистику кодов ответа лучше через метрики [[prometheus-grafana|Prometheus]], а не через логи!).
</details>
