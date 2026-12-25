---
title: "NET.KB — Справочник по .NET, веб-разработке и инфраструктуре"
short_title: "Главная"
---

Технический справочник по экосистеме **.NET 10, ASP.NET Core, Blazor, PostgreSQL, MS SQL, брокерам сообщений, наблюдаемости, Docker, OpenShift/Kubernetes, Azure Pipelines, тестированию, архитектуре и алгоритмам для лайвкодинга**.

Формат заметок: **одна статья = одна узкая инженерная тема** (проблема на практике, устройство под капотом, примеры кода, типовые ошибки, контрольная задача с разбором).

<!-- STATS_BAR -->

## Разделы справочника

<!-- DIRECTORY_GRID -->

## Структура репозитория

- **`vault/`** — исходники статей в Markdown с `[[wikilinks]]` (директория совместима с Obsidian: настроены граф и обратные ссылки).
- **`examples/`** — компилируемое решение `.NET 10` (`LibraryExamples.slnx`) с примерами кода и автотестами (`xUnit`).
- **`infra/`** — комментированные `docker-compose.yml` (PostgreSQL, MS SQL, RabbitMQ, Kafka, Prometheus, Grafana, Loki, OpenTelemetry, ELK), SQL-скрипты и манифесты OpenShift / Azure Pipelines.
- Полный перечень тем и статус наполнения — в разделе [[roadmap|Карта тем]].
