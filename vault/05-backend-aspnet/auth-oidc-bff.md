---
title: "Аутентификация: OAuth 2.0, OIDC, JWT vs Cookies и паттерн BFF для Blazor/SPA"
short_title: "OAuth 2.0, OIDC и BFF"
section: "05-backend-aspnet"
order: 4
level: "Senior"
read_time: "7 мин"
logos: ["dotnet", "blazor", "angular"]
tags: ["auth", "oauth2", "oidc", "jwt", "bff", "security", "cookies"]
summary: "Почему хранить JWT в localStorage опасно, в чём разница между OAuth 2.0 и OIDC, зачем нужен паттерн BFF и грабли Data Protection в OpenShift."
---

> [!problem] Боль в продакшене
> SPA на [[angular-for-dotnet-devs|Angular]] или [[blazor-render-modes|Blazor WASM]] хранит `access_token` и `refresh_token` в `localStorage`. Одна уязвимость XSS в стороннем npm-пакете — и злоумышленник крадёт токен у всех пользователей. Хуже того: сотрудника уволили и заблокировали в БД, но его JWT действует ещё 60 минут — и **отозвать JWT невозможно**, потому что он stateless!

## OAuth 2.0 vs OpenID Connect (OIDC) — без путаницы

- **OAuth 2.0** — протокол **авторизации** (делегирования доступа): выдаёт `access_token`, чтобы клиент мог ходить в API. Сам по себе он не говорит, *кто* пользователь.
- **OpenID Connect (OIDC)** — тонкий слой **аутентификации** поверх OAuth 2.0 (Keycloak, Duende IdentityServer, Entra ID / Azure AD): добавляет **`id_token`** (JWT с профилем пользователя: `sub`, `email`, `name`) и стандартный поток **Authorization Code Flow + PKCE**.

*(Никогда больше не используйте старый **Implicit Flow** — он официально устарел и небезопасен!)*

## Главная дилемма фронтенда: JWT в `localStorage` vs HttpOnly Cookie + BFF

| Подход | Как работает | Риски и плюсы |
| :--- | :--- | :--- |
| **Токены в браузере (`localStorage` / `sessionStorage`)** | SPA сам ходит в Keycloak (PKCE), кладёт JWT в `localStorage` и шлёт `Authorization: Bearer ...` | Любой XSS крадёт токен насовсем! Зато проще для мобилок и публичных API. |
| **Паттерн BFF (Backend-for-Frontend) — современный стандарт!** | Тонкий ASP.NET Core / YARP бэкенд рядом с SPA. Токены (Access + Refresh) хранятся **только на сервере** (в зашифрованной сессии/Redis). Браузер получает лишь **`HttpOnly; Secure; SameSite=Strict` Cookie**! | **JS вообще не видит токенов!** XSS не может их украсть; мгновенный отзыв сессии при увольнении; защита от CSRF через `SameSite` + заголовок `X-CSRF: 1`. |

### Как BFF выглядит на практике в .NET (Blazor / Angular):
1. Пользователь нажимает «Войти» → браузер уходит на `/bff/login` → BFF редиректит на Keycloak / Entra ID (Auth Code + PKCE + Client Secret, который безопасно лежит на сервере!).
2. Keycloak возвращает `code` на `/signin-oidc` → BFF обменивает его на `access_token` + `refresh_token`, сохраняет их в Redis/TicketStore и выдаёт браузеру `HttpOnly` Cookie.
3. Angular / Blazor WASM шлёт обычный `fetch("/api/orders")` с этой кукой → BFF (например, на базе **YARP**) автоматически подставляет `Authorization: Bearer <access_token>` (и сам рефрешит его при истечении!) и проксирует запрос в микросервисы!

## JWT: короткий TTL + Reference Tokens

Если микросервисы внутри кластера общаются по JWT:
- Держи срок жизни `access_token` коротким (**5–15 минут**).
- Не пихай в claims JWT 200 прав доступа (раздует HTTP-заголовок > 8 КБ и сломает Nginx/HAProxy!). Храни там `sub`, `tenant_id`, базовые роли, а тонкую авторизацию (Policy / Resource-based `IAuthorizationHandler`) проверяй через [[caching-hybridcache-redis|кэш]] или БД.
- Если нужен **мгновенный отзыв** токена без BFF — используй **Reference Token** (случайная строка, которую API Gateway проверяет через introspection/кэш) или короткий denylist отозванных `jti` в Redis.

## Критичные грабли ASP.NET Core в Kubernetes / OpenShift: Data Protection Keys!

> [!warning] Почему пользователей «выкидывает из аккаунта» на каждом клике после деплоя 2 реплик!
> ASP.NET Core шифрует Auth Cookies и Antiforgery-токены через **Data Protection API**. По умолчанию ключ шифрования генерируется **локально внутри каждого пода**!
> Под №1 выдал юзеру куку, зашифрованную Ключом А → следующий запрос попал на Под №2 с Ключом Б → Под №2 не может расшифровать куку и отвечает **`401 Unauthorized`**!

**Обязательное исправление для любого кластера (>1 реплики):** сохраняй ключи Data Protection в общее хранилище (Redis, PostgreSQL или PersistentVolume):

```csharp
// Program.cs — все реплики в OpenShift читают общие ключи из Redis!
builder.Services.AddDataProtection()
    .SetApplicationName("shop-bff")
    .PersistKeysToStackExchangeRedis(redisConnection, "DataProtection-Keys");
```

## Практическое задание

> [!practice] Задача
> У тебя корпоративный портал на Blazor + ASP.NET Core API в OpenShift (3 реплики). Сейчас авторизация работает на Cookie (`AddAuthentication().AddCookie()`), но тестировщик жалуется: «Я залогинился, обновил страницу — и меня снова выкинуло на экран логина, причём через раз!». Назови две наиболее вероятные причины и как их проверить.

<details>
<summary>Показать разбор и решение</summary>

1. **Не настроен общий Data Protection Key Ring** (`PersistKeysToStackExchangeRedis` / `PersistKeysToDbContext`): 3 пода имеют 3 разных ключа шифрования кук — попадаешь на «свой» под → пускает, попадаешь на другой → `401`.
2. **Не настроен `UseForwardedHeaders()` за TLS-терминирующим прокси (OpenShift Route / Nginx):** браузер идёт по `HTTPS`, но OpenShift Route шлёт трафик в под по `HTTP :8080`. Без `UseForwardedHeaders` (`X-Forwarded-Proto`) ASP.NET Core думает, что схема `http`, и либо формирует неправильный `redirect_uri` для OIDC (`http://...` вместо `https://...`), либо кука с флагом `Secure` ведёт себя некорректно!
</details>

**См. также:** [[browser-rendering-pipeline|CORS и Cookies в браузере]], [[openshift-kubernetes|OpenShift Route и несколько реплик]], [[blazor-render-modes|Blazor Render Modes]].
