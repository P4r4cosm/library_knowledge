---
title: "ASP.NET Core Pipeline: Middleware, Minimal APIs vs Controllers и ProblemDetails (RFC 9457)"
short_title: "Middleware и ProblemDetails"
section: "05-backend-aspnet"
order: 5
level: "Middle+"
read_time: "6 мин"
logos: ["dotnet", "csharp"]
tags: ["aspnet-core", "middleware", "minimal-api", "problemdetails", "rfc9457", "backend"]
summary: "Правильный порядок Middleware в ASP.NET Core, когда выбирать Minimal APIs вместо Controllers и единый формат ошибок ProblemDetails через IExceptionHandler."
---

> [!problem] Боль в продакшене
> В микросервисе один эндпоинт при ошибке возвращает `{ "error": "bad" }`, второй — голую строку `"Not found"`, третий — стектрейс C# с HTML-страницей! Фронтенд на [[angular-for-dotnet-devs|Angular]] / [[blazor-render-modes|Blazor]] сходит с ума от парсинга ошибок. А после добавления нового Middleware авторизации перестали работать CORS-запросы из браузера, потому что перепутали порядок `app.Use...()`.

## Middleware Pipeline — «матрёшка» обработки запроса

Каждый Middleware получает `HttpContext` и вызывает `await next(context)`. То, что написано **до `next`**, выполняется на входе запроса; то, что **после `next`** — на обратном пути ответа. **Порядок регистрации в `Program.cs` критичен!**

![Схема ASP.NET Core Middleware Pipeline и правильного порядка вызовов](../diagrams/aspnet-pipeline.svg)

```csharp
// Эталонный порядок в Program.cs (.NET 8-10):
app.UseExceptionHandler();   // 1. Ловит ВСЕ необработанные исключения ниже по цепочке!
app.UseForwardedHeaders();   // 2. Восстанавливает HTTPS и IP клиента за OpenShift Route / Nginx!
app.UseRouting();            // 3. Сопоставляет маршрут с эндпоинтом
app.UseCors();               // 4. Строго ПОСЛЕ Routing и ДО Auth!
app.UseAuthentication();     // 5. Кто пользователь? (читает JWT / Cookie)
app.UseAuthorization();      // 6. Можно ли ему сюда? (Policy / Roles)
app.UseRateLimiter();        // 7. Лимитируем (уже знаем UserId / TenantId!)
app.UseOutputCache();        // 8. Кэш HTTP-ответов
app.MapEndpoints();          // 9. Наши Minimal APIs / Controllers
```

## Единый стандарт ошибок: `IExceptionHandler` + `ProblemDetails` (RFC 9457)

В современном .NET 8–10 не нужно писать кривые `try/catch` в каждом контроллере или кастомный `ErrorHandlingMiddleware`! Есть встроенный интерфейс **`IExceptionHandler`** + **`AddProblemDetails()`**, который возвращает международный стандарт **RFC 9457** (`Content-Type: application/problem+json`) с `TraceId` из [[opentelemetry-dotnet|OpenTelemetry]]!

```csharp
// 1. Регистрация в Program.cs
builder.Services.AddProblemDetails(opt =>
{
    opt.CustomizeProblemDetails = ctx =>
    {
        // Прикрепляем TraceId к КАЖДОЙ ошибке — пользователь шлёт его в саппорт, мы за 2 сек находим трейс!
        ctx.ProblemDetails.Extensions["traceId"] = Activity.Current?.Id ?? ctx.HttpContext.TraceIdentifier;
    };
});
builder.Services.AddExceptionHandler<DomainExceptionHandler>();

// 2. Реализация IExceptionHandler (можно регистрировать цепочку хендлеров!)
public sealed class DomainExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken ct)
    {
        var (status, title) = exception switch
        {
            KeyNotFoundException => (StatusCodes.Status404NotFound, "Ресурс не найден"),
            InvalidOperationException => (StatusCodes.Status409Conflict, "Конфликт состояния"),
            _ => (StatusCodes.Status500InternalServerError, "Внутренняя ошибка сервера")
        };

        httpContext.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                // В Production НЕ светим exception.Message для 500-х (утечка SQL / путей)!
                Detail = status < 500 ? exception.Message : null
            }
        });
    }
}
```

## Minimal APIs vs Controllers в .NET 9/10

Миф: *«Minimal APIs — это только для игрушечных демо на 10 строчек»*.
На деле в .NET 8–10 Minimal APIs идеально ложатся на [[architecture-vsa-clean-modmonolith|Vertical Slice Architecture]] (один файл = один эндпоинт + `MapGroup("/api/orders")` + `IEndpointFilter`), работают быстрее контроллеров (меньше аллокаций на запрос), поддерживают строгие `Results<Ok<OrderDto>, NotFound, ValidationProblem>` (для автоматической генерации OpenAPI в `.NET 9/10`!) и совместимы с [[source-generators-native-aot|Native AOT]].

| Когда выбрать Minimal APIs | Когда остаться на Controllers |
| :--- | :--- |
| Новые микросервисы, VSA, высоконагруженные BFF/шлюзы, Native AOT | Огромный существующий проект на контроллерах, сложный OData / JSON Patch / legacy `ModelBinder` |

> [!warning] Грабли Middleware в ASP.NET Core
> 1. **Конструктор Middleware вызывается 1 раз как Singleton!** Если вы внедрите `AppDbContext` (`Scoped`) в конструктор `class MyMiddleware(RequestDelegate next, AppDbContext db)` — словите [[di-lifetimes-captive-dependency|Captive Dependency]]! Внедряйте `Scoped`-сервисы **в метод `InvokeAsync(HttpContext ctx, AppDbContext db)`** (или реализуйте интерфейс `IMiddleware`, который разрешается из DI на каждый запрос).
> 2. **Не используйте `throw new NotFoundException()` для штатных веток 404/400 в высоконагруженных API:** генерация стектрейса исключения дорогая. Возвращайте `TypedResults.NotFound()` / паттерн `Result<T>`, а `IExceptionHandler` оставляйте для неожиданных сбоев и доменных инвариантов.

## Практическое задание

> [!practice] Задача
> Фронтенд на `https://ui.corp.ru` шлёт `GET https://api.corp.ru/api/orders` с заголовком `Authorization: Bearer ...`. В `Program.cs` написано:
> ```csharp
> app.UseAuthentication();
> app.UseAuthorization();
> app.UseCors("AllowUi");
> ```
> Браузер падает с ошибкой CORS на preflight-запросе `OPTIONS` со статусом `401 Unauthorized`. Почему так произошло и как починить?

<details>
<summary>Показать разбор и решение</summary>

По спецификации [[browser-rendering-pipeline|CORS]] браузер **НЕ отправляет** заголовок `Authorization` (и куки) в preflight-запросе `OPTIONS`!
Поскольку `UseAuthorization()` стоит **ДО** `UseCors()`, ASP.NET Core пытается авторизовать анонимный `OPTIONS`-запрос и отклоняет его с `401`, так и не дойдя до `UseCors()`!

**Исправление:** поставить `app.UseCors("AllowUi");` **ДО** `app.UseAuthentication()` и `app.UseAuthorization()` — тогда CORS-middleware сам перехватит `OPTIONS` и вернёт `204 No Content` с нужными `Access-Control-Allow-*` заголовками.
</details>
