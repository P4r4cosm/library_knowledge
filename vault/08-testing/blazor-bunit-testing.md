---
title: "Тестирование Blazor-компонентов в bUnit: разметка, DI, события и JSInterop"
short_title: "bUnit: тесты Blazor"
section: "08-testing"
order: 2
level: "Middle+"
read_time: "6 мин"
logos: ["blazor", "xunit", "dotnet"]
tags: ["bunit", "blazor", "testing", "xunit", "frontend"]
summary: "Как тестировать Razor-компоненты в миллисекундах без запуска браузера, проверять HTML через MarkupMatches, мокировать сервисы и JSInterop."
---

> [!problem] Боль в продакшене
> В [[blazor-render-modes|Blazor]]-админке сложная форма с условной валидацией, кнопкой «Удалить», вызовом JS-модалки и асинхронной загрузкой данных. Поднимать ради проверки каждой кнопки Playwright + браузер слишком долго (минуты на прогон), а ручное тестирование пропускает регрессии при каждом рефакторинге.

## Что такое bUnit

**bUnit** — это библиотека для Unit/компонентного тестирования Blazor поверх [[testing-xunit-testcontainers|xUnit]] (или NUnit).
Она **не запускает браузер**: bUnit поднимает реальный рендерер Blazor прямо в памяти .NET, рендерит твой `.razor` компонент в виртуальный DOM (AngleSharp) и позволяет:
- передавать `[Parameter]` и `[CascadingParameter]`;
- кликать по кнопкам (`cut.Find("button").Click()`) и вводить текст в `<input>` (`Change(...)`);
- сравнивать итоговый HTML через семантический **`MarkupMatches(...)`** (игнорирует лишние пробелы и порядок атрибутов!);
- подменять любые DI-сервисы и **фейкать `IJSRuntime` (`JSInterop`)**!

100 bUnit-тестов пролетают за **< 1 секунды** прямо на `dotnet test` в [[azure-pipelines-yaml|Azure Pipelines]]!

## Пример: тестируем реальный Blazor-компонент

*(Посмотри живой компонент `OrderCounterCard.razor` в `examples/05-BlazorMiniApp` и тесты к нему!)*

```csharp
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class OrderCounterCardTests : TestContext
{
    [Fact]
    public void ClickingIncrement_UpdatesCounter_AndInvokesCallback()
    {
        // Arrange: регистрируем фейковый сервис в DI-контейнере bUnit
        Services.AddSingleton<IPriceFormatter>(new RubPriceFormatter());
        int? notifiedCount = null;

        // Act: рендерим компонент с параметрами
        var cut = RenderComponent<OrderCounterCard>(parameters => parameters
            .Add(p => p.InitialCount, 1)
            .Add(p => p.UnitPrice, 500m)
            .Add(p => p.OnCountChanged, c => notifiedCount = c));

        // Кликаем по кнопке "+"
        cut.Find("button[data-testid='inc-btn']").Click();

        // Assert: проверяем DOM и callback
        Assert.Equal(2, notifiedCount);
        cut.Find("[data-testid='total']").MarkupMatches(
            "<span data-testid=\"total\">1000 ₽</span>");
    }

    [Fact]
    public void AsyncLoad_WaitsForState_AndHandlesJsInterop()
    {
        // Настраиваем фейковый JSInterop (например, navigator.clipboard.writeText)
        JSInterop.SetupVoid("navigator.clipboard.writeText", _ => true).SetVoidResult();

        var cut = RenderComponent<AsyncOrderView>();

        // WaitForAssertion ждёт завершения асинхронного OnInitializedAsync без Thread.Sleep!
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Заказ #42", cut.Markup);
        });
    }
}
```

## Четыре правила хороших bUnit-тестов

1. **Выбирайте элементы по `data-testid="..."`**, а НЕ по CSS-классам (`.btn-primary`) или вложенности `div > div:nth-child(2)`. Дизайнер сменит классы — и хрупкие тесты посыпятся!
2. **Не тестируйте вёрстку до последнего `<div>`:** проверяйте поведение — появился ли текст ошибки, задизейблилась ли кнопка, вызвался ли `EventCallback`, отправился ли правильный параметр в сервис.
3. **Асинхронные компоненты тестируйте через `cut.WaitForState(...)` или `cut.WaitForAssertion(...)`**, а НЕ через `await Task.Delay(500)`.
4. **Используйте `JSInterop.Mode = JSRuntimeMode.Strict` (по умолчанию):** если компонент неожиданно вызовет неподготовленный JS-метод, тест сразу подсветит это. А для сторонних UI-китов (MudBlazor, Radzen), которые дёргают много JS, включайте `JSRuntimeMode.Loose`.

> [!warning] Чего bUnit НЕ тестирует
> bUnit **не исполняет реальный JavaScript**, не считает CSS-раскладку (см. [[browser-rendering-pipeline|Layout/Reflow]]) и не проверяет реальное SignalR-соединение. Поэтому здоровая пирамида для Blazor такая:
> - **bUnit:** 80% — логика компонентов, формы, валидация, условный рендеринг.
> - **Playwright (E2E):** 5–10 критичных сквозных сценариев (логин через [[auth-oidc-bff|OIDC]], оформление заказа, оплата) в настоящем Chromium!

## Практическое задание

> [!practice] Задача
> У тебя компонент `DeleteOrderButton.razor` вызывает перед удалением нативный браузерный `confirm("Удалить заказ?")` через `IJSRuntime.InvokeAsync<bool>("confirm", ...)` и при ответе `true` вызывает `IOrderApi.DeleteAsync(OrderId)`. Как написать два bUnit-теста (пользователь нажал «ОК» и пользователь нажал «Отмена»)?

<details>
<summary>Показать разбор и решение</summary>

```csharp
[Theory]
[InlineData(true, 1)]
[InlineData(false, 0)]
public void DeleteButton_RespectsJsConfirmDialog(bool confirmed, int expectedCalls)
{
    var fakeApi = new FakeOrderApi();
    Services.AddSingleton<IOrderApi>(fakeApi);

    // Мокаем возвращаемое значение JS confirm() прямо через встроенный bUnit JSInterop!
    JSInterop.Setup<bool>("confirm", _ => true).SetResult(confirmed);

    var cut = RenderComponent<DeleteOrderButton>(p => p.Add(x => x.OrderId, 42));
    cut.Find("button[data-testid='delete-btn']").Click();

    Assert.Equal(expectedCalls, fakeApi.DeletedIds.Count);
}
```
Быстро, 100% детерминированно, без браузера и без единого `Task.Delay`!
</details>
