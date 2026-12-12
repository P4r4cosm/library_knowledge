# AGENTS.md — Правила работы с базой знаний NET.KB

Этот файл задаёт стандарты для AI-агентов при добавлении и редактировании материалов в репозитории.

## Архитектура репозитория
- `vault/` — Obsidian Vault (источник истины). Один файл = одна узкая инженерная тема (2–3 экрана).
- `examples/` — компилируемое решение `.NET 10` (`LibraryExamples.slnx`) с реальными тестами (`xUnit`).
- `infra/` — комментированные `docker-compose.yml`, SQL-скрипты и манифесты K8s/OpenShift/Azure Pipelines.
- `tools/SiteBuilder/` — zero-dependency генератор статического сайта на `.NET 10`.

## Как добавлять новую статью
1. Используй шаблон `vault/_templates/note-template.md`.
2. Стиль: Middle → Senior, без воды и общих фраз. Обязательны блоки:
   - `> [!problem]` — конкретная боль в продакшене;
   - механика под капотом + копируемый код (`.NET 10`, PostgreSQL/MS SQL);
   - `> [!warning]` — частые грабли в проде;
   - `> [!practice]` + `<details><summary>Показать разбор и решение</summary>` — практическое задание.
3. Обязательно проставляй перекрёстные `[[wikilinks]]` на смежные статьи (и добавляй обратные ссылки где уместно).
4. Указывай логотипы в `logos: [...]` из доступных файлов в `tools/SiteBuilder/assets/logos/*.svg`.
5. Отмечай готовую тему в `vault/roadmap.md`.

## Обязательная верификация перед коммитом
```powershell
dotnet run --project tools/SiteBuilder/SiteBuilder.csproj   # должен завершиться с кодом 0 (0 битых wikilinks!)
dotnet test examples/LibraryExamples.slnx                   # все тесты зелёные!
```
