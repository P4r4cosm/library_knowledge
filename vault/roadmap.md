---
title: "Роадмап развития: Middle → Senior .NET Web Developer"
short_title: "Роадмап"
---

Структурированная карта навыков современного Senior .NET-разработчика. Отмеченные пункты уже разобраны в базе знаний (кликай по ссылкам); неотмеченные — задел для пополнения базы (шаблон лежит в `vault/_templates/note-template.md`).

> [!note] Какие важные темы добавлены сверх базового списка
> Помимо БД, брокеров, мониторинга, внутренностей C#, Blazor/Angular/MAUI, Docker/OpenShift, Azure Pipelines, xUnit/bUnit и AI-агентов, для уровня Senior критичны ещё 5 блоков:
> 1. **ASP.NET Core Pipeline & Resilience:** DI Lifetimes (`Captive Dependency`), `IHttpClientFactory` + Polly v8 (`Microsoft.Extensions.Http.Resilience`), `HybridCache` + Redis.
> 2. **Безопасность и Auth:** OAuth 2.0 / OIDC, JWT vs Reference Token, паттерн **BFF** для Blazor/Angular, Data Protection API в k8s/OpenShift.
> 3. **Конкурентность и распределённые данные:** Optimistic vs Pessimistic Locking (`xmin`/`rowversion`), Idempotency Key, Saga.
> 4. **Диагностика продакшена:** `dotnet-counters`, `dotnet-trace`, `dotnet-dump`, `dotnet-gcdump` внутри контейнеров OpenShift.
> 5. **API-контракты и протоколы:** gRPC, SignalR + Redis Backplane, Keyset Pagination, ProblemDetails (RFC 9457), `.NET Aspire`.

---

## 01. Базы данных, SQL и ORM
- [x] [[ef-core-change-tracker|EF Core: Change Tracker, AsNoTracking и массовые операции]]
- [x] [[ef-core-query-optimization|EF Core: N+1, Cartesian Explosion, SplitQuery и Compiled Queries]]
- [x] [[dapper-vs-ef-core|Dapper vs EF Core: когда писать голый SQL]]
- [x] [[sql-indexes-internals|Индексы в PostgreSQL и MS SQL: B-Tree, Heap/Clustered, INCLUDE, EXPLAIN]]
- [x] [[sql-views-matviews-triggers|Views, Materialized Views, Триггеры и T-SQL vs PL/pgSQL]]
- [x] [[sql-isolation-mvcc-rcsi|Уровни изоляции транзакций, MVCC в Postgres vs блокировки в MS SQL (RCSI)]]
- [x] [[postgres-vacuum-bloat-partitioning|Партиционирование таблиц, VACUUM / Autovacuum и bloat в PostgreSQL]]
- [x] [[sql-keyset-pagination|Keyset (Cursor) Pagination vs OFFSET/LIMIT на миллионах строк]]

## 02. Брокеры сообщений и Event-Driven
- [x] [[rabbitmq-architecture|RabbitMQ: Exchanges, Bindings, QoS (Prefetch), Ack/Nack и DLX/DLQ]]
- [x] [[transactional-outbox|Transactional Outbox & Inbox: надёжная доставка без 2PC]]
- [x] [[kafka-fundamentals|Apache Kafka: Partitions, Consumer Groups, Offsets и отличия от RabbitMQ]]
- [x] [[masstransit-saga-patterns|MassTransit / Wolverine в .NET: топологии, Saga State Machine и Scheduled Redelivery]]
- [ ] Schema Registry (Avro/Protobuf) и версионирование контрактов событий

## 03. Логирование, метрики и трассировка
- [x] [[opentelemetry-dotnet|OpenTelemetry + Serilog в .NET: Logs, Metrics, Traces и Correlation]]
- [x] [[loki-vs-elasticsearch|Grafana Loki vs Elasticsearch (ELK): архитектура, цена и запросы]]
- [x] [[prometheus-grafana|Prometheus, PromQL, RED/USE метрики и дашборды Grafana]]
- [x] [[otel-collector-sampling-tempo|OpenTelemetry Collector, Sampling (Head vs Tail) и распределённый трейсинг в Tempo/Jaeger]]

## 04. Низкоуровневый C# и .NET Runtime
- [x] [[dotnet-memory-gc|Память в .NET: Stack/Heap, Boxing, GC Gen0/1/2, LOH/POH и утечки]]
- [x] [[span-memory-allocations|Zero-Allocation C#: Span, Memory, ArrayPool и stackalloc]]
- [x] [[ienumerable-materialization|Материализация: IEnumerable vs IQueryable, множественная итерация и IAsyncEnumerable]]
- [x] [[async-await-internals|async/await под капотом: State Machine, ThreadPool, ValueTask и CancellationToken]]
- [x] [[dotnet-production-diagnostics|Диагностика продакшена: dotnet-counters, dotnet-dump, dotnet-gcdump, dotnet-trace]]
- [x] [[benchmarkdotnet-perf|BenchmarkDotNet: как правильно мерить перформанс и не обмануть себя]]
- [x] [[source-generators-native-aot|Source Generators и Native AOT в .NET 9/10]]

## 05. Backend и ASP.NET Core
- [x] [[di-lifetimes-captive-dependency|DI Lifetimes, Captive Dependency, IServiceScopeFactory и Keyed Services]]
- [x] [[httpclient-resilience|HttpClient, Sockets Exhaustion, DNS Rotation и Polly v8 Resilience]]
- [x] [[caching-hybridcache-redis|Кэширование: HybridCache (.NET 9/10), Redis и защита от Cache Stampede]]
- [x] [[auth-oidc-bff|OAuth 2.0, OIDC, JWT vs Cookies и паттерн BFF для Blazor/SPA]]
- [x] [[aspnet-middleware-problemdetails|Middleware Pipeline, Minimal APIs vs Controllers, Filters и ProblemDetails (RFC 9457)]]
- [x] [[grpc-and-signalr-backplane|gRPC и SignalR (WebSockets + Redis Backplane для нескольких реплик)]]
- [x] [[ratelimiting-channels-shutdown|Rate Limiting, Output Caching, Channel<T> и Graceful Shutdown]]

## 06. Frontend, Browser, Blazor и MAUI
- [x] [[browser-rendering-pipeline|Устройство браузера: Event Loop, DOM/CSSOM, Reflow/Repaint, CORS, Cookies]]
- [x] [[blazor-render-modes|Blazor (.NET 8–10): SSR, Server, WASM, Auto, жизненный цикл и оптимизация]]
- [x] [[angular-for-dotnet-devs|Angular глазами .NET-разработчика: Standalone, Signals, RxJS и DI]]
- [x] [[maui-blazor-hybrid|.NET MAUI и Blazor Hybrid: BlazorWebView, нативные API и компромиссы]]
- [ ] HTTP/2, HTTP/3 (QUIC), WebSockets vs SSE и оптимизация Core Web Vitals

## 07. DevOps: Docker, OpenShift/K8s и Azure Pipelines
- [x] [[docker-for-dotnet|Docker для .NET: Multi-stage, Chiseled образы, кэш слоёв и Compose]]
- [x] [[openshift-kubernetes|Kubernetes и OpenShift: Probes, Routes, SCC (random UID!) и локальный запуск]]
- [x] [[azure-pipelines-yaml|Azure Pipelines YAML: Stages, Templates, кэширование и деплой]]
- [x] [[dotnet-aspire-orchestration|.NET Aspire как локальный оркестратор сервисов, БД и телеметрии]]
- [x] [[helm-kustomize-configs|Helm Charts и Kustomize для управления конфигами dev/stage/prod]]

## 08. Тестирование
- [x] [[testing-xunit-testcontainers|Unit vs Integration тесты: xUnit, WebApplicationFactory и Testcontainers]]
- [x] [[blazor-bunit-testing|Тестирование Blazor-компонентов в bUnit: разметка, DI, события и JSInterop]]
- [ ] Нагрузочное тестирование API (k6 / NBomber) и Contract Testing

## 09. Архитектура и распределённые системы
- [x] [[architecture-vsa-clean-modmonolith|Clean Architecture vs Vertical Slice vs Modular Monolith]]
- [x] [[concurrency-locking-idempotency|Конкурентность: Optimistic/Pessimistic Locking и Idempotency Key]]
- [ ] DDD на практике: Агрегаты, Value Objects, Domain Events и границы контекстов
- [ ] Паттерны микросервисов: Saga (Orchestration vs Choreography), API Gateway (YARP)

## 10. Работа с AI-агентами
- [x] [[ai-agents-best-practices|AI-агенты в разработке: контекст, Skills/Rules/MCP и Knowledge Base в Git]]
