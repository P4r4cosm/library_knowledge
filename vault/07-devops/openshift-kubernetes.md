---
title: "Kubernetes и OpenShift для .NET-бэкендера: Probes, Routes, SCC и локальный запуск"
short_title: "Kubernetes и OpenShift"
section: "07-devops"
order: 2
level: "Senior"
read_time: "8 мин"
logos: ["openshift", "kubernetes", "docker"]
tags: ["openshift", "kubernetes", "k8s", "probes", "scc", "devops"]
summary: "Базовые сущности K8s, ключевые отличия OpenShift (Routes, SCC со случайным UID!), правильные Health Probes для ASP.NET Core и как тренироваться локально."
---

> [!problem] Боль в продакшене
> Контейнер прекрасно работает локально в Docker Desktop, но после деплоя в **OpenShift** падает со статусом `CrashLoopBackOff`: то `Permission denied` при записи файла, то `Failed to bind to http://[::]:80`, то под убивается каждые 2 минуты при старте миграций, а при выкатке новой версии пользователи ловят 502-е ошибки (нет zero-downtime).

## Что такое OpenShift по отношению к Kubernetes

**OpenShift = Enterprise Kubernetes от Red Hat + встроенная «обвязка» безопасности и CI/CD.**
90% манифестов (`Deployment`, `Service`, `ConfigMap`, `Secret`, `CronJob`, `HPA`) абсолютно идентичны ванильному Kubernetes! Разница — в **Routes**, **Projects** (обёртка над Namespace) и жёсткой политике безопасности **SCC**.

![Схема трафика OpenShift/Kubernetes: Route, Service, Pods, Probes и Random UID](../diagrams/openshift-flow.svg)

## Главные сущности K8s / OpenShift, которые нужно понимать

1. **Pod:** минимальная единица (обычно 1 контейнер твоего .NET API). Смертен и эфемерен — IP-адрес меняется при каждом пересоздании.
2. **Deployment:** следит, чтобы всегда было запущено `replicas: 3` здоровых подов, и управляет плавной выкаткой (`RollingUpdate`).
3. **Service (`ClusterIP`):** стабильное внутреннее DNS-имя и балансировщик перед подами (`http://orders-api.shop.svc.cluster.local:8080`).
4. **Route (OpenShift) / Ingress (K8s):** пускает внешний HTTPS-трафик извне кластера в `Service` (обычно терминирует TLS на уровне HAProxy — `edge` termination!).
5. **ConfigMap & Secret:** конфиги и пароли, пробрасываемые в контейнер как переменные окружения (`ConnectionStrings__Default`) или примонтированные файлы (`appsettings.Production.json`).

## Главная особенность OpenShift: Random UID (SCC `restricted-v2`)!

> [!warning] Почему образы из Docker Hub падают в OpenShift
> По умолчанию OpenShift **запрещает `root`** и запускает контейнер от **произвольного случайного UID** (например, `1000670000`), но всегда с группой **`GID = 0` (`root`)**!
>
> Что из этого следует для твоего .NET-образа:
> 1. **Порт строго `> 1024`** (в .NET 8–10 по умолчанию `8080`, в старом .NET был `80` → падение!).
> 2. **Никакой записи в `/app`!** Если приложению нужны временные файлы — пишите в `/tmp` или примонтированный `emptyDir` volume, а если нужно писать в папку образа — дайте права группе `0` (`chgrp -R 0 /dir && chmod -R g=u /dir`).
> 3. **Логи — только в `stdout`** (см. [[opentelemetry-dotnet|OpenTelemetry & Serilog]]), а ключи шифрования кук — в Redis/БД (см. [[auth-oidc-bff|Data Protection]]).

## Три пробы (Probes) и Graceful Shutdown — без них нет Zero-Downtime!

| Проба | Что спрашивает K8s/OpenShift | Что будет при провале | Что проверять в ASP.NET Core |
| :--- | :--- | :--- | :--- |
| **`startupProbe`** | «Ты уже запустился?» | Ждёт до таймаута (пока прогревается кэш / JIT), не убивает раньше времени | `/health/live` |
| **`livenessProbe`** | «Ты не завис намертво?» | **Убивает и перезапускает под!** | **ТОЛЬКО самочувствие процесса** (без проверки БД! Иначе при моргании Postgres K8s убьёт все твои поды!) |
| **`readinessProbe`** | «Тебе можно слать трафик?» | **Убирает под из Service**, но не убивает | Проверка критичных зависимостей (БД, RabbitMQ) + готовность после старта |

```csharp
// Program.cs — разделяем Liveness (пустой!) и Readiness (с тегом "ready")!
builder.Services.AddHealthChecks()
    .AddNpgSql(connStr, name: "postgres", tags: ["ready"]);

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") });
```

### Graceful Shutdown (как убрать `502 Bad Gateway` при деплое)
Когда OpenShift останавливает старый под, он одновременно шлёт `SIGTERM` процессу И асинхронно обновляет правила роутера. Чтобы Kestrel не обрубил уже летящие запросы:
- Добавьте в манифест `lifecycle.preStop.exec.command: ["sleep", "5"]` (даёт HAProxy 5 секунд убрать под из балансировки!)
- Задайте `terminationGracePeriodSeconds: 30` — ASP.NET Core аккуратно доработает текущие запросы.

Готовые аннотированные манифесты смотри в `infra/04-openshift-k8s/deployment-aspnet.yaml` и `route-openshift.yaml`, а как управлять конфигами для dev/stage/prod — в [[helm-kustomize-configs|Helm vs Kustomize]]. Для масштабирования WebSockets/SignalR на >1 реплику см. [[grpc-and-signalr-backplane|gRPC и SignalR Backplane]].

## Как потрогать это локально на Windows (без кластера компании)

- **Самый лёгкий и быстрый путь (Kubernetes 1-в-1 как в проде):** **`kind`** (Kubernetes in Docker) или **`k3d`** / встроенный Kubernetes в Docker Desktop / Rancher Desktop. 90% навыков (Deployment, Probes, ConfigMap, `kubectl logs`, `kubectl exec`, `port-forward`) идентичны OpenShift!
- **Настоящий локальный OpenShift:** **OpenShift Local (CRC — CodeReady Containers)** от Red Hat — но он тяжёлый (требует ~9–12 ГБ свободной RAM и 4 vCPU в виртуальной машине). Для повседневной практики дома `kind`/`k3d` + `kubectl` (почти копия `oc`) намного удобнее!

## Практическое задание

> [!practice] Задача (изучи `infra/04-openshift-k8s/deployment-aspnet.yaml`)
> Разработчик повесил проверку подключения к PostgreSQL (`AddNpgSql`) на **`livenessProbe`**. Ночью PostgreSQL перезагрузился на 15 секунд для апдейта. Что произойдёт со всеми 10 подами .NET-сервиса и как правильно было настроить пробы?

<details>
<summary>Показать разбор и решение</summary>

Поскольку проверка БД висела на **`livenessProbe`**, Kubernetes/OpenShift решит, что все 10 подов «сломались», и **начнёт массово убивать и перезапускать их** (`CrashLoopBackOff` + экспоненциальные паузы 10s, 20s, 40s, 80s!). Когда Postgres поднимется через 15 секунд, сервис ещё несколько минут будет лежать в рестартах и добивать базу холодным стартом.

**Правильно:** проверка БД/брокеров должна быть **только в `readinessProbe`** (под временно перестаёт получать трафик, но остаётся живым и мгновенно возвращается в строй через 2 секунды после оживления БД!). `livenessProbe` проверяет только, что сам процесс жив (`Predicate = _ => false`).
</details>
