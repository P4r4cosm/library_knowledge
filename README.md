# NET.KB — Справочник по .NET, веб-разработке и инфраструктуре

Структурированная база технических заметок по **.NET 10, ASP.NET Core, Blazor, Angular, PostgreSQL, MS SQL, RabbitMQ, Kafka, OpenTelemetry, Grafana/Loki/Prometheus, Docker, OpenShift/K8s, Azure Pipelines, xUnit/bUnit и архитектуре**.

- **Веб-версия (GitHub Pages):** `https://p4r4cosm.github.io/library_knowledge/` (светлая/тёмная тема, поиск, граф связей, локальная отметка прочитанных статей).
- **Obsidian:** директория `vault/` открывается напрямую как Obsidian Vault с настроенным графом и `[[wikilinks]]`.

## Структура репозитория

```text
library_knowledge/
├── vault/                  # Markdown-статьи, [[wikilinks]] и SVG-схемы (Obsidian Vault)
│   ├── 01-databases/       # EF Core, Dapper, PostgreSQL, MS SQL, T-SQL, Индексы, MVCC, VACUUM, Keyset
│   ├── 02-messaging/       # RabbitMQ, Transactional Outbox/Inbox, Apache Kafka, MassTransit & Saga
│   ├── 03-observability/   # OpenTelemetry, Serilog, Loki vs Elasticsearch, Prometheus, Grafana, Sampling
│   ├── 04-dotnet-internals/# GC, LOH, Span<T>, ArrayPool, IEnumerable, async/await, Diagnostics, AOT
│   ├── 05-backend-aspnet/  # DI, HttpClient/Resilience, In-Memory vs Redis, HybridCache, OIDC/BFF, gRPC/SignalR
│   ├── 06-frontend/        # Браузер, Blazor (.NET 8-10), Angular, MAUI & Blazor Hybrid
│   ├── 07-devops/          # Docker, OpenShift/K8s, Azure Pipelines, .NET Aspire, Helm vs Kustomize
│   ├── 08-testing/         # xUnit, Testcontainers, bUnit / Blazor tests
│   ├── 09-architecture/    # Clean vs VSA vs Modular Monolith, Locking & Idempotency
│   ├── 10-ai-agents/       # Контекст, Skills/Rules/MCP, хранение документации в Git
│   └── diagrams/           # SVG-схемы и макеты интерфейсов
├── examples/               # Компилируемое решение .NET 10 (`LibraryExamples.slnx`) и xUnit-тесты
├── infra/                  # Комментированные docker-compose.yml, SQL-скрипты и K8s/CI манифесты
└── tools/SiteBuilder/      # Zero-dependency генератор статического сайта на .NET 10
```

## Локальный запуск

### 1. Сборка и просмотр сайта
```powershell
dotnet run --project tools/SiteBuilder/SiteBuilder.csproj
python -m http.server 8080 -d _site
# http://localhost:8080
```

### 2. Примеры кода и тесты (.NET 10)
```powershell
dotnet test examples/LibraryExamples.slnx
dotnet run --project examples/01-EfCoreAndDapper
dotnet run --project examples/03-DotNetInternals
```

### 3. Локальные стенды (Docker Compose)
```powershell
# PostgreSQL 17 + PgAdmin (+ --profile mssql для MS SQL 2022)
docker compose -f infra/01-databases/docker-compose.yml up -d

# RabbitMQ (http://localhost:15672) + Kafka KRaft + Kafka UI (http://localhost:8085)
docker compose -f infra/02-messaging/docker-compose.yml up -d

# Grafana (http://localhost:3000) + Prometheus + Loki + OTel (+ --profile elk)
docker compose -f infra/03-observability/docker-compose.yml up -d
```
