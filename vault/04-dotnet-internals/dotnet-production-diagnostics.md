---
title: "Диагностика продакшена .NET в контейнерах: dotnet-counters, gcdump, dump и trace"
short_title: "Диагностика прода (.NET Tools)"
section: "04-dotnet-internals"
order: 5
level: "Senior"
read_time: "7 мин"
logos: ["dotnet", "openshift", "docker"]
tags: ["diagnostics", "dotnet-dump", "dotnet-gcdump", "dotnet-counters", "dotnet-trace", "openshift"]
summary: "Как расследовать утечку памяти, 100% CPU и ThreadPool Starvation прямо внутри живого контейнера OpenShift/K8s с помощью официальных CLI-утилит .NET."
---

> [!problem] Боль в продакшене
> Под с .NET 10 в [[openshift-kubernetes|OpenShift]] раз в 4 часа стабильно вырастает с 250 МБ до 2 ГБ RAM и убивается по `OOMKilled` (или зависает со 100% CPU). Логи [[loki-vs-elasticsearch|Loki]] чистые, ошибок нет. Локально на ноутбуке проблема не воспроизводится. Как заглянуть внутрь живого процесса и найти точную строку кода / тип объекта, который жрёт память?

## Четыре официальных инструмента диагностики .NET

| Утилита | Что снимает | Влияние на прод | Когда использовать |
| :--- | :--- | :--- | :--- |
| **`dotnet-counters`** | Живые счётчики (GC Heap, Gen0/1/2, Allocation Rate, ThreadPool Queue, Lock Contention, Exceptions/sec) | Минимальное (~0%) | **Шаг №1 всегда!** Быстро понять: это утечка RAM, GC-шторм, ThreadPool Starvation или поток исключений? |
| **`dotnet-gcdump`** | Только **граф ссылок управляемых объектов** (типы, размеры, пути к GC Root) — без сырой памяти/паролей! | Короткая пауза Gen2 GC | **Утечки памяти!** Файл весит 5–30 МБ (вместо 2 ГБ полного дампа!), открывается в VS / Rider / PerfView. |
| **`dotnet-trace`** | Сэмплы стеков CPU (`.nettrace` / FlameGraph в Speedscope!) | Низкое (~2–5% CPU) | **Высокий CPU** или медленный запрос — показывает, какой конкретно метод жжёт процессор. |
| **`dotnet-dump`** | **Полный дамп памяти** (все потоки, стеки, значения переменных, нативная память!) + CLI-анализатор `analyze` | Замораживает процесс на секунды (осторожно с Liveness Probe!) | **Deadlock, ThreadPool Starvation, зависание потоков**, падение нативного кода или когда `gcdump` не хватило. |

## Как снять диагностику в живом контейнере OpenShift / K8s

Проблема современных [[docker-for-dotnet|Chiseled-образов]]: внутри контейнера **нет ни `bash`, ни `dotnet-dump`**! Есть два чистых способа уровня Senior:
1. **Ephemeral Debug Container (Kubernetes 1.25+ / OpenShift 4.12+):** подключаете временный контейнер с утилитами в **то же PID-пространство и общую `/tmp`** (где лежит диагностический сокет `dotnet-diagnostic-<pid>-*-socket`!):
   ```bash
   oc debug pod/orders-api-7d9f --image=mcr.microsoft.com/dotnet/sdk:10.0 --target=orders-api
   ```
2. Либо в диагностическом sidecar / образе с установленным `dotnet-dump` в `/tools` (и обязательно писать дампы в `/tmp` — помним про read-only root filesystem в OpenShift!).

## Рабочие команды на каждый тип аварии

```bash
# 1. Находим PID .NET-процесса (в контейнере это почти всегда PID 1)
dotnet-counters ps

# 2. Живой мониторинг GC, ThreadPool и исключений прямо в консоли!
dotnet-counters monitor -p 1 --counters System.Runtime,Microsoft.AspNetCore.Hosting

# 3. Подозреваем утечку RAM: снимаем лёгкий GC-дамп (10 МБ) и копируем на ноут через oc cp
dotnet-gcdump collect -p 1 -o /tmp/leak.gcdump
# На своей машине: oc cp orders-api-7d9f:/tmp/leak.gcdump ./leak.gcdump

# 4. Подозреваем 100% CPU: пишем 30-секундный CPU-профиль в формат Speedscope (FlameGraph!)
dotnet-trace collect -p 1 --duration 00:00:30 --format Speedscope -o /tmp/cpu.speedscope.json

# 5. Завис ThreadPool / Deadlock: снимаем полный дамп и смотрим стеки всех потоков!
dotnet-dump collect -p 1 -o /tmp/hang.dmp
dotnet-dump analyze /tmp/hang.dmp
```

### Главные команды внутри `dotnet-dump analyze` (SOS):
- `clrthreads` — список всех управляемых потоков (сразу видно, если 150 потоков в `ThreadPool`!).
- `parallelstacks` (или `pstacks`) — **киллер-команда!** Схлопывает 200 одинаковых стеков в одно дерево: мгновенно видно *«184 потока застряли в `Task.Wait()` на строке `PaymentClient.cs:42`»* (см. [[async-await-internals|Sync-over-Async]])!
- `dumpheap -stat` — гистограмма объектов в куче по типу и суммарному размеру (в конце списка — главные пожиратели памяти!).
- `gcroot <address>` — показывает, **кто именно** (какой `static` или `Singleton`) держит объект в памяти и не даёт [[dotnet-memory-gc|GC]] его собрать!

> [!warning] Не снимайте `dotnet-dump` на единственной живой реплике под трафиком!
> 1. Во время создания полного дампа (`dotnet-dump collect`) процесс .NET **полностью останавливается** на несколько секунд — если сработает `livenessProbe`, OpenShift убьёт под на полпути!
> 2. **Профессиональный приём в OpenShift/K8s:** перед снятием дампа уберите у проблемного пода лейбл селектора `Service` (например, `oc label pod orders-api-7d9f app-`) — трафик мгновенно уйдёт на здоровые поды, OpenShift поднимет новый под взамен, а старый останется жить для спокойного снятия `gcdump`/`dump` без влияния на пользователей!

## Практическое задание

> [!practice] Задача
> Ты подключил `dotnet-counters monitor -p 1` к подтормаживающему ASP.NET Core сервису и видишь такую картину:
> - `CPU Usage`: `8%`
> - `GC Heap Size`: `140 MB` (стабильно)
> - `ThreadPool Thread Count`: `96` (и растёт!)
> - `ThreadPool Queue Length`: `420` (очередь задач не убывает!)
>
> Какой диагноз ты поставишь за 5 секунд и какую следующую команду запустишь, чтобы найти виновный метод?

<details>
<summary>Показать разбор и решение</summary>

**Диагноз:** классический **ThreadPool Starvation** (голодание пула потоков — см. [[async-await-internals|async/await]]): CPU почти свободен (`8%`), память в норме, но потоки `ThreadPool` массово заблокированы на синхронном ожидании (`.Result` / `.Wait()` / `lock` вокруг I/O), из-за чего 420 новых HTTP-запросов томятся в `ThreadPool Queue`!

**Следующий шаг:** снять дамп (`dotnet-dump collect -p 1 -o /tmp/tp.dmp`) и в `dotnet-dump analyze` выполнить **`pstacks`** (`parallelstacks`) — он сразу покажет стек, в котором застряло большинство потоков (например, `Monitor.Wait` / `Task.InternalWaitCore` → точный метод и файл!).
</details>
