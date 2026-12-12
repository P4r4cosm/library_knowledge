---
title: "HttpClient без боли: Sockets Exhaustion, DNS Rotation и Polly v8 Resilience"
short_title: "HttpClient и Resilience"
section: "05-backend-aspnet"
order: 2
level: "Middle+"
read_time: "6 мин"
logos: ["dotnet", "csharp"]
tags: ["httpclient", "polly", "resilience", "circuit-breaker", "aspnet-core"]
summary: "Почему new HttpClient() в using роняет сервер по портам, почему static HttpClient ломается при смене DNS и как настроить StandardResilienceHandler."
---

> [!problem] Боль в продакшене
> Микросервис ходит в платёжный шлюз по HTTP. Вариант 1: разработчик обернул `using var client = new HttpClient()` — под нагрузкой сервер умер с `SocketException: Address already in use` (закончились эфемерные порты ОС из-за тысяч сокетов в состоянии `TIME_WAIT`). Вариант 2: коллега сделал `static readonly HttpClient`, и после переключения IP платёжного шлюза в DNS сервис **перестал достукиваться до шлюза до полного рестарта подов**!

## Почему и `using new HttpClient()`, и голый `static HttpClient` плохи

1. **`using var client = new HttpClient()` → Sockets Exhaustion:**
   При `Dispose()` `HttpClient` закрывает TCP-соединение, но ОС держит сокет в состоянии `TIME_WAIT` ещё **60–240 секунд**. При 300 исходящих запросов/сек свободные порты (их ~16k–28k) кончаются за минуту!
2. **Наивный `static HttpClient` → Stale DNS:**
   `HttpClient` держит постоянные соединения в пуле бесконечно и **не перечитывает DNS**, пока соединение живо. В облаках и [[openshift-kubernetes|Kubernetes/OpenShift]] IP-адреса сервисов и балансировщиков меняются регулярно!

## Два правильных решения в современном .NET 8–10

### Способ 1 (рекомендуемый в ASP.NET Core): Typed Client + `IHttpClientFactory`
`IHttpClientFactory` управляет пулом `HttpMessageHandler` за тебя: переиспользует TCP-сокеты, а каждые **2 минуты** (по умолчанию) аккуратно ротирует хендлер, чтобы подхватывать свежий DNS!

### Способ 2 (для библиотек/консолей без DI): `static HttpClient` с `SocketsHttpHandler.PooledConnectionLifetime`
```csharp
private static readonly HttpClient SharedClient = new(new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(2) // принудительная ротация DNS!
});
```

## Отказоустойчивость в .NET 8–10: `Microsoft.Extensions.Http.Resilience` (Polly v8)

Сеть **всегда** моргает. Внешний сервис может вернуть `503 Service Unavailable`, `429 Too Many Requests` или просто повиснуть на 2 минуты.
В современном .NET больше не нужно руками собирать старые громоздкие политики Polly v7 — есть официальный пакет **`Microsoft.Extensions.Http.Resilience`** (поверх сверхбыстрого zero-allocation Polly v8!):

```csharp
// Program.cs: одна строчка добавляет 5 уровней защиты сразу!
builder.Services
    .AddHttpClient<IPaymentClient, PaymentClient>(client =>
    {
        client.BaseAddress = new Uri("https://payments.internal/");
    })
    .AddStandardResilienceHandler(options =>
    {
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(3);
        options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(10);
        options.Retry.MaxRetryAttempts = 3;
        options.Retry.UseJitter = true; // случайная задержка, чтобы не устроить DDoS!
        options.CircuitBreaker.FailureRatio = 0.5;
        options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
    });
```

### Что делает этот пайплайн (снаружи внутрь):
1. **Rate Limiter:** ограничивает исходящий поток.
2. **Total Request Timeout (10s):** общий лимит времени вместе со всеми ретраями.
3. **Retry (3 попытки + Exponential Backoff + Jitter):** повторяет при `5xx`, `408`, `429`, сетевых ошибках. **Jitter** размазывает повторные запросы во времени, чтобы 50 подов не ударили по ожившему сервису в одну миллисекунду!
4. **Circuit Breaker (Предохранитель):** если >50% запросов падают — размыкает цепь на 30 сек и **мгновенно** отдаёт ошибку локально, давая упавшему соседу время восстановиться (Fail Fast!).
5. **Attempt Timeout (3s):** таймаут одной конкретной попытки.

> [!warning] Смертельные грабли с Retry на POST-запросах!
> Представь: ты отправил `POST /charge` (списать 10 000 ₽), платёжный шлюз деньги **списал**, но ответ потерялся в сети по таймауту (3s). Polly делает Retry — и **деньги списываются второй раз!**
>
> **Правило Senior:** никогда не включайте автоматический Retry для неидемпотентных `POST`/`PATCH` без **Idempotency-Key** на стороне сервера (см. [[concurrency-locking-idempotency|Идемпотентность]])!

## Практическое задание

> [!practice] Задача
> В сервисе зарегистрирован `Typed HttpClient`:
> ```csharp
> builder.Services.AddHttpClient<CatalogClient>();
> ```
> И кто-то внедрил `CatalogClient` в `Singleton`-сервис `PriceCalculator`. Чем это опасно и почему `IHttpClientFactory` здесь перестанет защищать от устаревшего DNS?

<details>
<summary>Показать разбор и решение</summary>

`AddHttpClient<CatalogClient>()` регистрирует `CatalogClient` как **`Transient`**. Внедряя его в `Singleton`, мы получаем классическую [[di-lifetimes-captive-dependency|Captive Dependency]]!
`CatalogClient` захватывает один экземпляр `HttpClient` и его `HttpMessageHandler` **навсегда** — фабрика больше никогда не сможет его пересоздать, и **DNS-ротация сломается**!

**Решение:** либо сделать `PriceCalculator` `Scoped`/`Transient`, либо настроить `SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) }` + `SetHandlerLifetime(Timeout.InfiniteTimeSpan)` если клиент реально обязан жить в `Singleton`.
</details>
