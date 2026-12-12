---
title: ".NET MAUI и Blazor Hybrid: BlazorWebView, нативные API и реальные компромиссы"
short_title: "MAUI и Blazor Hybrid"
section: "06-frontend"
order: 4
level: "Middle+"
read_time: "5 мин"
logos: ["dotnet", "blazor", "csharp"]
tags: ["maui", "blazor-hybrid", "mobile", "desktop", "cross-platform"]
summary: "Как Blazor Hybrid исполняет Razor-компоненты нативно внутри .NET MAUI без WebAssembly и без сервера, и когда такой стек окупается."
---

> [!problem] Боль в продакшене
> У компании уже есть корпоративный веб-портал на [[blazor-render-modes|Blazor]] (каталог, формы, складской учёт). Бизнес просит: «Сделайте то же самое приложением на Android-терминалы сбора данных (со сканером штрихкодов, Bluetooth-принтером и работой оффлайн) и на Windows-десктоп, но отдельной команды мобильщиков у нас нет».

## Как работает .NET MAUI + Blazor Hybrid под капотом

Многие путают **Blazor Hybrid** с Blazor WebAssembly или с обычной обёрткой сайта в WebView. Это **принципиально другая архитектура**:

1. **Нет WebAssembly и нет удалённого сервера!** Твой C#-код компилируется и исполняется **нативно** в .NET-процессе самого устройства (Android, iOS, Windows, macOS) — с полной скоростью, многопоточностью и прямым доступом к файловой системе, SQLite, камере, GPS и Bluetooth!
2. **`BlazorWebView`** — это нативный контрол MAUI, который просто рисует HTML/CSS внутри локального системного WebView (Edge WebView2 на Windows, Android WebView, WKWebView на iOS/macOS).
3. **Связь C# ↔ WebView происходит напрямую в памяти процесса** (in-process interop) — без HTTP, без WebSocket/SignalR и без задержек сети!

```text
┌──────────────────────────────────────────────────────────┐
│  .NET MAUI App Process (Android / iOS / Windows / macOS) │
│                                                          │
│  ┌──────────────────────────┐    In-Process Interop      │
│  │ Razor Components (.razor)│ ◄───────────────────────►  │
│  │ + Shared Razor Class Lib │   ┌──────────────────────┐ │
│  └────────────┬─────────────┘   │ BlazorWebView (DOM)  │ │
│               │ прямой вызов    │ HTML + CSS рендеринг │ │
│               ▼                 └──────────────────────┘ │
│  ┌──────────────────────────┐                            │
│  │ Native APIs (MAUI)       │                            │
│  │ Камера, GPS, SQLite, BLE │                            │
│  └──────────────────────────┘                            │
└──────────────────────────────────────────────────────────┘
```

## Общая библиотека компонентов (RCL) для Web и Mobile!

Самый сильный паттерн (именно так устроен официальный шаблон `.NET MAUI Blazor Hybrid and Web App` в .NET 9/10):
- **`MyApp.Shared`** (Razor Class Library): все `.razor` страницы, CSS, модели и интерфейсы сервисов (`IBarcodeScanner`, `IStorageService`).
- **`MyApp.Web`**: веб-хост на Blazor SSR/WASM + веб-реализации интерфейсов.
- **`MyApp.Maui`**: мобильный/десктопный хост + нативные реализации через `Microsoft.Maui.Essentials` (`Geolocation`, `SecureStorage`, `Connectivity`, камера):

```csharp
// В MyApp.Shared — платформа-независимый интерфейс
public interface IDeviceInfoService
{
    string GetPlatformName();
    Task<string?> ReadSecretAsync(string key);
}

// В MyApp.Maui — нативная реализация через Keychain (iOS) / Keystore (Android)!
public sealed class MauiDeviceInfoService : IDeviceInfoService
{
    public string GetPlatformName() => DeviceInfo.Current.Platform.ToString();
    public Task<string?> ReadSecretAsync(string key) => SecureStorage.Default.GetAsync(key);
}
```

## Честные плюсы и грабли MAUI + Blazor Hybrid

| Плюсы | Минусы / Грабли |
| :--- | :--- |
| **80–90% переиспользования UI и C#-логики** с веб-версией на Blazor | Выглядит как веб-интерфейс внутри нативной оболочки (не идеальные iOS/Android системные жесты, если не стараться) |
| Полноценный оффлайн (локальный SQLite + EF Core прямо на телефоне!) | Размер APK/IPA начинается от ~25–40 МБ (внутри .NET runtime) |
| Не нужен XAML для вёрстки (можно писать привычный HTML/CSS!) | Сборка под iOS всё равно требует macOS (локально или macOS-агент в [[azure-pipelines-yaml|Azure Pipelines]]) |
| Полноценный доступ к железу без ограничений песочницы браузера | На слабых Android-терминалах старый системный Android WebView может не поддерживать свежий CSS |

> [!tip] Когда выбирать MAUI + Blazor Hybrid, а когда нет
> **ДА:** внутренние B2B/корпоративные мобильные и десктопные клиенты, складские/полевые приложения, когда команда знает C#/Blazor и хочет общую кодовую базу с вебом.
> **НЕТ:** флагманское B2C-приложение уровня банковского супераппа со сложными 120 FPS нативными анимациями и жёсткими требованиями к размеру (тут лучше нативный Swift/Kotlin или Flutter).

## Практическое задание

> [!practice] Задача
> Твоё приложение на Blazor Hybrid должно работать на Android-планшете курьера в подвале (без интернета) и показывать список доставок, позволяя отмечать заказ доставленным. Как организовать хранение и синхронизацию данных, когда интернет появится?

<details>
<summary>Показать разбор и решение</summary>

1. **Локальная БД на устройстве:** `SQLite` + `EF Core` (храним в `FileSystem.AppDataDirectory`).
2. **Очередь локальных команд (клиентский аналог [[transactional-outbox|Outbox]]):** при клике «Доставлено» пишем в локальный SQLite статус заказа + запись в таблицу `pending_sync_commands` с уникальным `IdempotencyKey` (`Guid.CreateVersion7()`).
3. **Синхронизация:** подписываемся на `Connectivity.Current.ConnectivityChanged` (из MAUI Essentials) + фоновый таймер — при появлении сети отправляем накопленные команды на сервер. Сервер обрабатывает их идемпотентно (см. [[concurrency-locking-idempotency|Idempotency Key]]).
</details>
