---
title: "Source Generators и Native AOT в .NET 9/10: жизнь без Reflection"
short_title: "Source Generators и Native AOT"
section: "04-dotnet-internals"
order: 7
level: "Senior"
read_time: "6 мин"
logos: ["csharp", "dotnet", "docker"]
tags: ["source-generators", "native-aot", "json", "regex", "performance", "dotnet-internals"]
summary: "Как Roslyn Source Generators заменяют медленную рефлексию генерацией C#-кода при компиляции, и когда реально стоит включать Native AOT."
---

> [!problem] Боль в продакшене
> Микросервис в [[openshift-kubernetes|OpenShift]] при автоскейлинге (HPA) стартует 4 секунды (пока Reflection, `System.Text.Json`, AutoMapper и JIT прогреваются!), съедает 180 МБ RAM ещё до первого запроса, а в горячих методах регулярные выражения и сериализация DTO тормозят и тратят память.

## Что такое Source Generators (и какие из них нужно использовать УЖЕ СЕЙЧАС)

**Roslyn Source Generator** запускается **во время `dotnet build`** (а не в рантайме!), анализирует твой код и дописывает чистые, строго типизированные `.g.cs` файлы прямо в сборку!
- **0 Reflection в рантайме**, мгновенный старт, ошибки видны при компиляции (а не в проде!).

### Четыре встроенных Source Generator-а .NET 8–10, которые окупаются в каждом проекте:

1. **`System.Text.Json` Source Generation (`[JsonSerializable]`):**
   Убирает рефлексию при сериализации JSON — старт быстрее до 40%, меньше аллокаций и совместимость с Native AOT!
   ```csharp
   public sealed record OrderDto(Guid Id, decimal Total, string Status);

   [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
   [JsonSerializable(typeof(OrderDto))]
   [JsonSerializable(typeof(List<OrderDto>))]
   public partial class ShopJsonContext : JsonSerializerContext;

   // Использование (или подключить в builder.Services.ConfigureHttpJsonOptions(...)):
   string json = JsonSerializer.Serialize(dto, ShopJsonContext.Default.OrderDto);
   ```

2. **`[GeneratedRegex]` (вместо `new Regex(...)`):**
   Генерирует сверхбыстрый специализированный C#-автомат без JIT-компиляции регулярки при старте:
   ```csharp
   public static partial class Validators
   {
       [GeneratedRegex(@"^ORD-\d{6}$", RegexOptions.CultureInvariant)]
       public static partial Regex OrderCodeRegex();
   }
   ```

3. **`[LoggerMessage]`:** zero-allocation структурированное логирование (разбирали в [[opentelemetry-dotnet|OpenTelemetry + Serilog]]).
4. **Сторонние генераторы вместо Reflection-библиотек:** **`Mapperly`** (вместо `AutoMapper` — генерирует обычное `new Dto { ... }` на этапе сборки!), **`Refit`** (HTTP-клиенты), **`StronglyTypedId`**.

## Что такое Native AOT в .NET 9/10

При публикации с `<PublishAot>true</PublishAot>` .NET-компилятор (ILC) заранее переводит C#/IL **напрямую в нативный машинный код** (ELF для Linux / EXE для Windows), выкидывает JIT-компилятор и **триммит** неиспользуемый код фреймворка!

| Параметр | Обычный .NET 10 (JIT + Chiseled) | .NET 10 Native AOT |
| :--- | :--- | :--- |
| **Время холодного старта** | ~300–800 мс | **~15–40 мс** (мгновенно!) |
| **Потребление RAM на старте** | ~60–120 МБ | **~15–30 МБ** |
| **Размер Docker-образа** | ~105 МБ | **~20–35 МБ** (scratch / chiseled-aot!) |
| **Пиковый throughput через 10 мин работы** | Часто **выше** на 5–15% (динамический PGO JIT знает реальные данные!) | Чуть ниже на сложных полиморфных вызовах |
| **Совместимость с библиотеками** | 100% экосистемы (EF Core, MassTransit, Blazor Server) | **Ограничена!** Нет `System.Reflection.Emit`, динамических прокси, части EF Core (только precompiled queries / Dapper AOT) |

> [!warning] Когда НЕ стоит тянуть Native AOT в боевой проект
> Если у тебя обычный корпоративный ASP.NET Core API с EF Core, AutoMapper/MediatR, Blazor Server или MassTransit, который крутится в OpenShift 24/7 — **обычный JIT + Chiseled + DATAS GC (см. [[dotnet-memory-gc|Память и GC]]) лучше и дешевле в поддержке!**
>
> **Где Native AOT реально сияет:**
> - **CLI-утилиты и DevOps-тулы** (как наш локальный генератор или утилиты CI);
> - **Serverless / AWS Lambda / Azure Functions / Scale-to-Zero микросервисы** (где критичен холодный старт 20 мс!);
> - **Ультралёгкие API Gateway (YARP), прокси, высокоплотные BFF и gRPC-сервисы** на Minimal APIs + Dapper AOT / Npgsql!

## Практическое задание

> [!practice] Задача (реальный пример `JsonSerializerContext` лежит в `examples/03-DotNetInternals` и проверен тестом в `examples/04-TestingXunitAndBunit`)
> Ты включил `<PublishAot>true</PublishAot>` в проекте Minimal API и увидел предупреждение компилятора **`IL2026` / `IL3050`** на строке `JsonSerializer.Serialize(order)`. Что означает это предупреждение и что случится в рантайме, если его проигнорировать?

<details>
<summary>Показать разбор и решение</summary>

`IL2026` (*RequiresUnreferencedCode*) и `IL3050` (*RequiresDynamicCode*) предупреждают, что дефолтный `JsonSerializer.Serialize(T)` использует **Reflection** и динамическую генерацию кода. При публикации Native AOT триммер вырежет метаданные свойств `Order` (или вообще отключит reflection-based сериализацию в `CreateSlimBuilder`), и в рантайме метод **упадёт с `NotSupportedException` / `InvalidOperationException`**!

**Исправление:** объявить `partial class AppJsonContext : JsonSerializerContext` с `[JsonSerializable(typeof(Order))]` и зарегистрировать его в `builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default));`. Все `IL2026`/`IL3050` исчезнут!
</details>
