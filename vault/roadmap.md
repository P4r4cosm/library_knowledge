---
title: "Карта тем справочника"
short_title: "Карта тем"
---

Структурированный перечень инженерных тем по .NET, базам данных, распределённым системам, фронтенду и инфраструктуре. Отмеченные пункты ссылаются на готовые статьи; остальные — запланированные разделы (шаблон заметки: `vault/_templates/note-template.md`).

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
- [x] [[caching-inmemory-vs-redis|Подходы к кэшированию: In-Memory в сервисе vs Redis, паттерны и политики вытеснения]]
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
- [x] [[solid-principles-dotnet|Принципы SOLID в .NET: реальный смысл, нарушения и границы применимости]]
- [x] [[kiss-yagni-dry|KISS, YAGNI и DRY (Rule of Three): защита от преждевременных абстракций]]
- [x] [[patterns-creational-dotnet|Порождающие паттерны в .NET: Factory, Abstract Factory, Builder, Singleton, Prototype, Object Pool]]
- [x] [[patterns-structural-dotnet|Структурные паттерны в .NET: Decorator, Adapter, Facade, Proxy, Composite и Bridge]]
- [x] [[patterns-behavioral-dotnet|Поведенческие паттерны в .NET: Strategy, Chain, State, Observer, Command, Template Method, Mediator, Specification]]
- [ ] DDD на практике: Агрегаты, Value Objects, Domain Events и границы контекстов
- [ ] Паттерны микросервисов: Saga (Orchestration vs Choreography), API Gateway (YARP)

## 10. Работа с AI-агентами
- [x] [[ai-agents-best-practices|AI-агенты в разработке: контекст, Skills/Rules/MCP и Knowledge Base в Git]]

## 11. Алгоритмы, структуры данных и лайвкодинг
- [x] [[livecoding-strategy-and-complexity|Алгоритмический лайвкодинг и Big-O: протокол прохождения, ограничения и оценка сложности]]
- [x] [[arrays-hashing-two-pointers-sliding-window|Массивы, хеш-таблицы, Two Pointers, Sliding Window и Prefix Sum в C#]]
- [x] [[linked-lists-stacks-queues-monotonic|Связные списки, стеки, очереди, Monotonic Stack и LRU Cache в C#]]
- [x] [[binary-search-and-sorting-intervals|Бинарный поиск (включая поиск по ответу), сортировки и интервалы]]
- [x] [[trees-bst-trie-and-heap|Деревья (DFS/BFS), BST, Trie и кучи (PriorityQueue в .NET)]]
- [x] [[graphs-bfs-dfs-topo-dijkstra-dsu|Графы: BFS, DFS, топологическая сортировка, Дейкстра и Union-Find (DSU)]]
- [x] [[backtracking-and-dynamic-programming|Backtracking (перебор с откатом) и динамическое программирование (DP)]]
- [x] [[dotnet-livecoding-applied-tasks|Прикладной лайвкодинг на C# / .NET: Concurrency, Rate Limiter, TTL Cache и код-ревью]]
- [ ] Битовые операции (Bit Manipulation), математика и теория чисел для интервью
- [ ] Дерево отрезков (Segment Tree) и дерево Фенвика (Fenwick Tree / BIT)
