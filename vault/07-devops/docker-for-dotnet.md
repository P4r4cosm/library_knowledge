---
title: "Docker для .NET-разработчика: Multi-stage, Chiseled образы, кэш слоёв и Compose"
short_title: "Docker для .NET"
section: "07-devops"
order: 1
level: "Middle+"
read_time: "6 мин"
logos: ["docker", "dotnet"]
tags: ["docker", "dockerfile", "chiseled", "docker-compose", "devops"]
summary: "Зачем бэкендеру хорошо знать Docker: правильный Multi-stage Dockerfile под .NET 10, кэширование dotnet restore, Chiseled образы и Docker Compose."
---

> [!problem] Боль в продакшене
> Образ простого .NET API весит **980 МБ** (потому что в прод положили весь `dotnet/sdk`!), собирается в CI по **6 минут** при каждой правке одной строчки кода (сломан кэш слоёв!), а в [[openshift-kubernetes|OpenShift]] вообще не стартует, потому что пытается слушать 80-й порт от `root`.

## Зачем Docker нужен именно разработчику (а не только DevOps)

1. **Локальные стенды за 1 команду:** поднять PostgreSQL 17, MS SQL, RabbitMQ, Kafka, Grafana + Loki (смотри готовые конфиги в папке `infra/` этого репозитория!) без засорения Windows.
2. **Интеграционные тесты через [[testing-xunit-testcontainers|Testcontainers]]:** `dotnet test` сам поднимает реальный Postgres в контейнере и удаляет его после прогона.
3. **Одинаковое поведение «у меня на ноуте» и в OpenShift:** сборка тонкого, безопасного, быстро стартующего образа.

## Идеальный Multi-stage `Dockerfile` для .NET 10

```dockerfile
# --- STAGE 1: Сборка (тяжёлый образ с SDK ~850 MB, в прод НЕ попадёт!) ---
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# 1. Сначала копируем ТОЛЬКО .csproj / .props и делаем restore!
# Пока пакеты NuGet не менялись, Docker берёт этот слой из кэша за 0.1 сек!
COPY ["Directory.Build.props", "./"]
COPY ["src/Orders.Api/Orders.Api.csproj", "src/Orders.Api/"]
RUN dotnet restore "src/Orders.Api/Orders.Api.csproj"

# 2. Только ТЕПЕРЬ копируем весь исходный код и публикуем
COPY . .
RUN dotnet publish "src/Orders.Api/Orders.Api.csproj" \
    -c Release \
    -o /app/publish \
    --no-restore

# --- STAGE 2: Продакшен-образ (Ubuntu Chiseled — ~105 MB, нет shell, non-root!) ---
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS final
WORKDIR /app

# В .NET 8/9/10 дефолтный порт уже 8080 (безопасно для non-root и OpenShift!)
EXPOSE 8080

# Копируем только готовые DLL из build-стадии
COPY --from=build /app/publish .

# Запускаемся от встроенного непривилегированного пользователя ($APP_UID = 1654)
USER $APP_UID

ENTRYPOINT ["dotnet", "Orders.Api.dll"]
```

### Что такое **Chiseled** образы (в .NET 8 / 9 / 10)?
Это минимальные образы Ubuntu без `bash`, `curl`, `apt` и пакетного менеджера:
- Весят в ~2 раза меньше обычного Debian-образа.
- Минимум CVE-уязвимостей (атакующему нечем закрепиться внутри контейнера!).
- **Важный нюанс с культурами/датами (Globalization):** в базовых Chiseled-образах нет `ICU` (режим `InvariantGlobalization`), поэтому для кириллицы/дат и **PostgreSQL/MS SQL** часто берут тег **`10.0-noble-chiseled-extra`** (там уже включены `icu` и `tzdata`!).

## Не забудь `.dockerignore`!

Без файла `.dockerignore` команда `COPY . .` утащит в Docker-контекст твои локальные `bin/`, `obj/`, `.git/` (сотни мегабайт!) и **сломает сборку внутри Linux-контейнера** из-за Windows-путей в `obj/project.assets.json`!
```text
**/bin/
**/obj/
.git/
.vs/
*.user
```

## Docker Compose: сети, healthchecks и тома

Все готовые примеры с детальными комментариями лежат в `infra/`:
- `infra/01-databases/docker-compose.yml` — PostgreSQL 17 + PgAdmin + MS SQL 2022
- `infra/02-messaging/docker-compose.yml` — RabbitMQ + Kafka (KRaft) + Kafka UI
- `infra/03-observability/docker-compose.yml` — Prometheus + Grafana + Loki + Promtail + OTel Collector (+ профиль Elasticsearch/Kibana)

**Три полезных флага для `docker-compose.yml`:**
- `depends_on` с `condition: service_healthy` — ждать реальной готовности Postgres (`pg_isready`), а не просто старта контейнера!
- `volumes` (named volume) — чтобы данные БД не исчезали после `docker compose down`.
- Внутри общей сети Compose контейнеры обращаются друг к другу **по имени сервиса** (`Host=postgres;Port=5432`), а НЕ по `localhost`!

## Практическое задание

> [!practice] Задача
> В твоём `Dockerfile` написано:
> ```dockerfile
> FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
> WORKDIR /src
> COPY . .
> RUN dotnet restore
> RUN dotnet publish -c Release -o /app/publish
> ```
> Почему при изменении комментария в одном файле `OrderController.cs` CI-сборка каждый раз заново скачивает все NuGet-пакеты из интернета? Как починить за 2 строчки?

<details>
<summary>Показать разбор и решение</summary>

Docker строит кэш **послойно сверху вниз**: как только изменился хотя бы 1 байт в `COPY . .`, инвалидируется кэш этого слоя и **всех слоёв ниже него** (включая `RUN dotnet restore`).

**Исправление:** скопировать сначала только `*.csproj` (и `Directory.Packages.props`), выполнить `RUN dotnet restore`, и только **после этого** делать `COPY . .` и `dotnet publish --no-restore`. Тогда слой `restore` будет браться из кэша мгновенно при любом изменении `.cs`-файлов!
</details>

**См. также:** [[openshift-kubernetes|OpenShift и Kubernetes]], [[azure-pipelines-yaml|Azure Pipelines]], [[testing-xunit-testcontainers|Testcontainers]].
