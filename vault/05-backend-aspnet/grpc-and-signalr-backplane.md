---
title: "gRPC (HTTP/2 + Protobuf) и SignalR (WebSockets + Redis Backplane в OpenShift)"
short_title: "gRPC и SignalR Backplane"
section: "05-backend-aspnet"
order: 6
level: "Senior"
read_time: "7 мин"
logos: ["dotnet", "redis", "openshift"]
tags: ["grpc", "protobuf", "signalr", "websockets", "redis", "http2"]
summary: "Когда для межсервисного общения gRPC рвёт REST/JSON, и почему SignalR без Redis Backplane и Sticky Sessions ломается при >1 реплике в OpenShift."
---

> [!problem] Боль в продакшене
> 1) Сервис `Pricing` вызывается из `Catalog` по 5000 раз в секунду через REST+JSON: 40% CPU тратится на сериализацию текстов JSON и расхождения DTO между командами.
> 2) В сервисе онлайн-уведомлений на **SignalR** увеличили число реплик в [[openshift-kubernetes|OpenShift]] с 1 до 3 — и половина пользователей **перестала получать уведомления**, а WebSocket-подключения начали сыпать ошибкой `404 Connection ID not found`!

## Часть 1. gRPC в .NET — золотой стандарт синхронного Service-to-Service

**gRPC** — это RPC-фреймворк поверх **HTTP/2** и бинарного формата **Protocol Buffers (`.proto`)**:
- **Контракт-первым (Schema-first):** файл `.proto` служит единым источником правды — компилятор сам генерирует C#-клиент, сервер и строго типизированные DTO (и для Go/Python/Java-соседей тоже!).
- **Быстрее и компактнее REST+JSON в 3–7 раз:** бинарная сериализация (поля нумеруются числами `1, 2, 3`, а не длинными строками `"customerEmail"`), сжатие заголовков HPACK и **мультиплексирование** сотен запросов внутри одного TCP-соединения HTTP/2!
- **4 типа вызовов:** Unary (запрос-ответ), Server Streaming (поток котировок/логов), Client Streaming, Bidirectional Streaming.

```protobuf
// pricing.proto
syntax = "proto3";
package pricing.v1;

service PricingService {
  rpc GetPrice (PriceRequest) returns (PriceReply);
}

message PriceRequest {
  int64 product_id = 1;
  string currency = 2;
}

message PriceReply {
  int64 amount_minor_units = 1; // Копейки/центы (в Protobuf нет decimal — не используйте float для денег!)
}
```

> [!warning] Главные грабли gRPC в Kubernetes / OpenShift!
> Обычный Kubernetes `Service` (`ClusterIP`) балансирует на уровне **L4 (TCP-соединения)**! Поскольку gRPC держит **одно долгоживущее HTTP/2 TCP-соединение**, весь трафик от `Catalog` прилипнет к **ОДНОМУ** поду `Pricing`, а остальные 4 пода будут простаивать!
>
> **Решения:**
> 1. **Client-side Load Balancing** в `Grpc.Net.Client` через Headless Service (`clusterIP: None` → DNS возвращает IP всех подов + `RoundRobinConfig`)!
> 2. Или L7-балансировка через **Service Mesh** (Istio / OpenShift Service Mesh / Envoy / Linkerd).
> 3. **Обратная совместимость `.proto`:** никогда не переиспользуйте номера удалённых полей (`reserved 4;`) и не меняйте тип поля по старому номеру!

## Часть 2. SignalR в реальном продакшене: WebSockets + Redis Backplane

**SignalR** — встроенный в ASP.NET Core движок реального времени (чаты, уведомления, статусы заказов, дашборды; под капотом именно на нём работает [[blazor-render-modes|Blazor InteractiveServer]]). Транспорт: **WebSockets** (с автоматическим откатом на Server-Sent Events → Long Polling).

Когда у тебя **2+ реплики в OpenShift**, возникают сразу две проблемы:

![Схема SignalR с Redis Backplane и Sticky Sessions в OpenShift](../diagrams/grpc-signalr-backplane.svg)

1. **Проблема подключения (`negotiate` → WebSocket):** клиент делает `POST /hub/negotiate` и попадает на Под #1, а следующий WebSocket-запрос `GET /hub?id=...` балансировщик отправляет на Под #2 → **`404`**, Под #2 не знает этот `ConnectionId`!
   - **Решение:** включить **Sticky Sessions** на OpenShift Route (HAProxy по умолчанию вешает куку роутера) ИЛИ отключить negotiate при чистых WebSockets (`SkipNegotiation = true, Transports = HttpTransportType.WebSockets`).
2. **Проблема рассылки между подами:** Клиент A подключён к Поду #1, Клиент B — к Поду #2. Когда Под #1 вызывает `Clients.User(userB).SendAsync(...)`, Под #1 ничего не знает о сокетах Пода #2!
   - **Решение — Redis Backplane** (2 строчки в `Program.cs`):

```csharp
// Все поды подписываются на каналы Redis Pub/Sub и мгновенно пересылают события друг другу!
builder.Services
    .AddSignalR()
    .AddStackExchangeRedis(builder.Configuration.GetConnectionString("Redis")!, opt =>
    {
        opt.Configuration.ChannelPrefix = RedisChannel.Literal("ShopSignalR");
    });
```

> [!tip] Не забывай про лимиты и аутентификацию WebSockets!
> - Браузерный `WebSocket` API **не позволяет передавать заголовок `Authorization: Bearer`** при handshake! SignalR передаёт JWT в query string `?access_token=...` — в `AddJwtBearer` нужно явно прочитать `context.Request.Query["access_token"]` внутри `OnMessageReceived` (и **никогда не логировать query string с токеном** в [[loki-vs-elasticsearch|Loki]]/ELK!).
> - В [[openshift-kubernetes|OpenShift Route]] увеличьте `haproxy.router.openshift.io/timeout`, иначе роутер будет разрывать тихие WebSocket-соединения каждые 30 секунд!

## Практическое задание

> [!practice] Задача
> В `.proto`-контракте микросервиса биллинга коллега описал сумму платежа как `double total = 2;`. Почему это опасная ошибка, и как правильно передавать денежные суммы в gRPC?

<details>
<summary>Показать разбор и решение</summary>

`double` / `float` — двоичные числа с плавающей точкой (`0.1 + 0.2 == 0.30000000000000004`), они гарантированно порождают ошибки округления копеек в финансовых расчётах!

**Два правильных способа в Protobuf:**
1. Хранить в **минимальных неделимых единицах** (копейках/центах) как `int64 amount_minor_units = 2;` (+ `string currency = 3;`).
2. Или Google-стандарт `google.type.Money` (`string currency_code`, `int64 units`, `int32 nanos`) / кастомный `DecimalValue`.
</details>
