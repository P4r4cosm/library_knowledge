# NET.KB — База знаний .NET Web-разработчика (Middle → Senior)

Личная инженерная база знаний с уклоном в **.NET 10, ASP.NET Core, Blazor, PostgreSQL, MS SQL, RabbitMQ, Kafka, OpenTelemetry, Grafana/Loki/Prometheus, Docker, OpenShift/K8s, Azure Pipelines, xUnit/bUnit и работу с AI-агентами**.

- **Читать онлайн (GitHub Pages):** `https://p4r4cosm.github.io/library_knowledge/` *(удобно читать с телефона в метро, сохраняется прогресс прочитанного, работает поиск и интерактивный граф связей!)*
- **Открыть в Obsidian:** просто открой папку `vault/` как Obsidian Vault — настроены `[[wikilinks]]`, обратные ссылки, цвета графа по разделам и SVG-схемы.

## Структура репозитория

```text
library_knowledge/
├── vault/                  # Obsidian Vault + исходники статей (Markdown + [[wikilinks]])
│   ├── 01-databases/       # EF Core, Dapper, PostgreSQL, MS SQL, T-SQL, Индексы, Views, Триггеры
│   ├── 02-messaging/       # RabbitMQ, Transactional Outbox/Inbox, Apache Kafka
│   ├── 03-observability/   # OpenTelemetry + Serilog, Loki vs Elasticsearch, Prometheus & Grafana
│   ├── 04-dotnet-internals/# GC, LOH, Boxing, Span<T>, ArrayPool, IEnumerable, async/await
│   ├── 05-backend-aspnet/  # DI & Captive Dependency, HttpClient/Polly v8, HybridCache/Redis, OIDC/BFF
│   ├── 06-frontend/        # Устройство браузера, Blazor (.NET 8-10), Angular, MAUI & Blazor Hybrid
│   ├── 07-devops/          # Docker Multi-stage/Chiseled, OpenShift/K8s, Azure Pipelines YAML
│   ├── 08-testing/         # xUnit, Testcontainers, bUnit / Blazor component tests
│   ├── 09-architecture/    # Clean vs VSA vs Modular Monolith, Locking & Idempotency
│   ├── 10-ai-agents/       # AI-агенты: контекст, Skills/Rules/MCP, Knowledge Base as Code
│   └── diagrams/           # SVG-схемы и макеты интерфейсов (RabbitMQ, Grafana, B-Tree, OpenShift...)
├── examples/               # Живое решение .NET 10 (`LibraryExamples.slnx`) с примерами и тестами
├── infra/                  # Готовые docker-compose.yml с комментариями, SQL-сиды и K8s/CI манифесты
└── tools/SiteBuilder/      # Zero-dependency генератор сайта на .NET 10 (олдовый ретро-интерфейс + граф)
```

## Быстрый старт локально

### 1. Собрать и открыть сайт локально
```powershell
dotnet run --project tools/SiteBuilder/SiteBuilder.csproj
python -m http.server 8080 -d _site
# Открой http://localhost:8080
```

### 2. Запустить C#-примеры и тесты (.NET 10)
```powershell
dotnet test examples/LibraryExamples.slnx
dotnet run --project examples/01-EfCoreAndDapper
dotnet run --project examples/03-DotNetInternals
```

### 3. Поднять локальные инфраструктурные стенды (Docker)
```powershell
# Базы данных: PostgreSQL 17 + PgAdmin (+ опционально --profile mssql для MS SQL 2022)
docker compose -f infra/01-databases/docker-compose.yml up -d

# Брокеры: RabbitMQ (http://localhost:15672) + Kafka KRaft + Kafka UI (http://localhost:8085)
docker compose -f infra/02-messaging/docker-compose.yml up -d

# Мониторинг: Grafana (http://localhost:3000) + Prometheus + Loki + OTel (+ --profile elk)
docker compose -f infra/03-observability/docker-compose.yml up -d
```

## Включение GitHub Pages (один раз в настройках репозитория)

После первого пуша зайди на GitHub → **Settings → Pages → Build and deployment → Source** → выбери **GitHub Actions**. Workflow `.github/workflows/deploy-pages.yml` автоматически соберёт сайт, прогонит тесты `.NET 10` и опубликует базу знаний!
