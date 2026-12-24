---
title: "Принципы SOLID в .NET: реальный смысл, нарушения и границы применимости"
short_title: "Принципы SOLID в .NET"
section: "09-architecture"
order: 3
read_time: "8 мин"
logos: ["csharp", "dotnet"]
tags: ["solid", "oop", "architecture", "csharp", "clean-code"]
summary: "Разбор всех пяти принципов SOLID на реальных примерах C#/.NET 10: какие проблемы сопровождения они решают и где превращаются в оверинжиниринг."
---

> [!problem] Проблема в продакшене
> Класс `OrderService` разросся до 1 800 строк: в одном методе валидация, расчёт скидок, `switch` по пяти платёжным шлюзам, отправка SMTP-письма и запись в PostgreSQL. Любая правка формата письма ломает расчёт НДС, добавить новый способ оплаты без страха регрессии невозможно, а для одного юнит-теста приходится мокать 11 зависимостей.

**SOLID** — не догма и не самоцель, а пять эвристик для снижения связанности (coupling) и стоимости изменений в долгоживущих проектах.

## 1. S — Single Responsibility Principle (Принцип единственной ответственности)

Частое искажение: *«класс должен делать ровно одну маленькую вещь»* (из-за этого плодят десятки классов-пустышек с одним методом).
Настоящая формулировка Роберта Мартина: **«У модуля должна быть только одна причина для изменения»** (один источник требований / один актор).

- Расчёт налогов меняется по требованиям бухгалтерии.
- Генерация PDF-счёта меняется по требованиям дизайна/маркетинга.
- Сохранение в БД меняется при рефакторинге схемы.

Если все три логики лежат в одном классе, правка PDF способна сломать налоги и порождает постоянные merge-конфликты. Разделение по акторам (или по фичам, см. [[architecture-vsa-clean-modmonolith|Vertical Slice Architecture]]) локализует изменения.

## 2. O — Open/Closed Principle (Принцип открытости/закрытости)

**Модуль должен быть открыт для расширения, но закрыт для модификации уже проверенного кода.**

Когда в проекте появляется 4-й способ расчёта доставки (`Courier`, `Pickup`, `Post`, `Express`), вместо раздувания `switch` во всех сервисах логику выносят в [[patterns-behavioral-dotnet|паттерн Strategy]] + DI:

```csharp
public interface IShippingCalculator
{
    string Method { get; }
    decimal Calculate(Order order);
}

public sealed class CourierShippingCalculator : IShippingCalculator
{
    public string Method => "courier";
    public decimal Calculate(Order order) => order.Total >= 5000m ? 0m : 450m;
}

// В .NET 8-10 удобно выбирать реализацию через Keyed Services (без switch!):
// builder.Services.AddKeyedSingleton<IShippingCalculator, CourierShippingCalculator>("courier");
public sealed class CheckoutService(IServiceProvider sp)
{
    public decimal GetShippingCost(Order order, string method)
    {
        var calc = sp.GetRequiredKeyedService<IShippingCalculator>(method);
        return calc.Calculate(order);
    }
}
```

Добавление нового перевозчика = новый класс + одна строка регистрации в DI. Старый код `CheckoutService` не трогается.

## 3. L — Liskov Substitution Principle (Принцип подстановки Лисков)

**Любой подтип должен корректно работать везде, где ожидается базовый тип, не ломая контракт и ожидания вызывающего кода.**

Классический баг в .NET — реализация интерфейса с броском `NotSupportedException`:

```csharp
// НАРУШЕНИЕ LSP: Readonly-репозиторий реализует полный IRepository<T>,
// но при вызове SaveAsync() взрывается в рантайме!
public sealed class ReadOnlyOrderRepository : IOrderRepository
{
    public Task<Order?> GetAsync(Guid id, CancellationToken ct) => ...;
    public Task SaveAsync(Order order, CancellationToken ct) =>
        throw new NotSupportedException("Этот репозиторий только для чтения!");
}
```

В самом .NET классический пример компромисса с LSP — `T[]` реализует `IList<T>`, но вызов `Add()` на массиве бросает `NotSupportedException`.
**Правило:** подтип не имеет права усиливать предусловия (требовать больше, чем базовый тип), ослаблять постусловия (возвращать `null`, если контракт обещал не-`null`) или бросать неожиданные исключения вместо выполнения контракта.

## 4. I — Interface Segregation Principle (Принцип разделения интерфейсов)

**Клиенты не должны зависеть от методов, которые они не используют.**

«Толстый» интерфейс `IOrderStore` с 15 методами заставляет read-only обработчик зависеть от операций записи и ломает LSP (пример выше). Решение — узкие ролевые интерфейсы:

```csharp
public interface IOrderReader
{
    Task<Order?> GetByIdAsync(Guid id, CancellationToken ct);
}

public interface IOrderWriter
{
    Task SaveAsync(Order order, CancellationToken ct);
}

// Один класс может реализовать оба, но клиенты запрашивают только нужную роль!
public sealed class EfOrderStore(AppDbContext db) : IOrderReader, IOrderWriter
{
    public Task<Order?> GetByIdAsync(Guid id, CancellationToken ct) => ...;
    public Task SaveAsync(Order order, CancellationToken ct) => ...;
}
```

## 5. D — Dependency Inversion Principle (Принцип инверсии зависимостей)

**Высокоуровневая бизнес-логика не должна зависеть от низкоуровневых деталей (SMTP, HttpClient, конкретный SDK платежей). Обе стороны должны зависеть от абстракции, причём абстракцию определяет клиент.**

```csharp
// Бизнес-логика определяет нужный ей контракт (не зависит от Stripe/ЮKassa SDK):
public interface IPaymentGateway
{
    Task<PaymentResult> ChargeAsync(Guid orderId, decimal amount, CancellationToken ct);
}

// Внедрение через DI (Dependency Injection — механизм реализации DIP!):
public sealed class PayOrderHandler(IPaymentGateway gateway)
{
    public Task<PaymentResult> HandleAsync(Guid orderId, decimal amount, CancellationToken ct) =>
        gateway.ChargeAsync(orderId, amount, ct);
}
```

Разница терминов: **DIP** — архитектурный принцип (куда направлены зависимости); **DI (Dependency Injection)** — способ передачи зависимостей (конструктор + DI-контейнер, см. [[di-lifetimes-captive-dependency|DI в ASP.NET Core]]).

## Частые ошибки (фанатичный SOLID)

> [!warning] Когда SOLID начинает вредить
> 1. **Механическое создание `IFooService` на каждый класс `FooService`:** если у сервиса ровно одна реализация, он не ходит во внешние системы и никогда не подменяется в тестах — интерфейс не даёт пользы, только усложняет навигацию (`F12` ведёт в интерфейс вместо кода). См. [[kiss-yagni-dry|KISS и YAGNI]].
> 2. **Преждевременный OCP:** выносить `if (isVip)` в 4 интерфейса и фабрику, когда вариантов всего два и третьего не предвидится, — чистый оверинжиниринг.
> 3. **Утечка деталей в абстракцию (ложный DIP):** интерфейс `IEmailSender` с параметром `SmtpClientConfig` или `IUserRepo`, возвращающий `IQueryable<User>` — это не инверсия зависимостей, а протекающая обёртка.

## Практическое задание

> [!practice] Задача
> В коде есть интерфейс и две реализации:
> ```csharp
> public interface INotifier
> {
>     Task SendEmailAsync(string email, string htmlBody, CancellationToken ct);
>     Task SendSmsAsync(string phone, string text, CancellationToken ct);
>     Task SendPushAsync(string deviceToken, string title, CancellationToken ct);
> }
> ```
> Сервис `TelegramNotifier` реализует `INotifier`, но в `SendEmailAsync` и `SendSmsAsync` бросает `NotImplementedException`. Какие два принципа SOLID здесь нарушены и как перепроектировать контракты?

<details>
<summary>Показать разбор и решение</summary>

Нарушены сразу **три принципа**:
1. **ISP:** жирный интерфейс заставляет каждую реализацию тащить чужие каналы доставки.
2. **LSP:** передача `TelegramNotifier` туда, где ждут `INotifier.SendEmailAsync`, роняет приложение в рантайме.
3. **OCP:** добавление нового канала (`Push`, `Telegram`, `Webhook`) вынуждает менять общий интерфейс `INotifier` и править **все** существующие классы.

**Решение:** либо разделить на узкие интерфейсы (`IEmailSender`, `ISmsSender`), либо — если каналы взаимозаменяемы в едином конвейере уведомлений — сделать полиморфный контракт под единый тип сообщения:
```csharp
public interface INotificationChannel
{
    NotificationChannelType Type { get; }
    Task SendAsync(NotificationMessage message, CancellationToken ct);
}
```
Теперь каждый канал реализует ровно свой класс без `NotImplementedException`, а добавление Telegram не меняет ни одного существующего файла.
</details>

**См. также:** [[kiss-yagni-dry|KISS, YAGNI и DRY]], [[patterns-structural-dotnet|Структурные паттерны]], [[patterns-behavioral-dotnet|Поведенческие паттерны]], [[di-lifetimes-captive-dependency|DI в ASP.NET Core]].
