# AGENTS.md — Правила работы с базой знаний NET.KB

Стандарты для добавления и редактирования материалов в репозитории.

## Архитектура репозитория
- `vault/` — Obsidian Vault (источник истины). Один файл = одна узкая инженерная тема (2–3 экрана).
- `examples/` — компилируемое решение `.NET 10` (`LibraryExamples.slnx`) с тестами (`xUnit`).
- `infra/` — комментированные `docker-compose.yml`, SQL-скрипты и манифесты K8s/OpenShift/Azure Pipelines.
- `tools/SiteBuilder/` — zero-dependency генератор статического сайта на `.NET 10`.

## Стиль и оформление новой статьи
1. Используй шаблон `vault/_templates/note-template.md`.
2. Тон: нейтральный, обезличенный технический справочник — без оценочных ярлыков вроде «Middle → Senior», без обращений «моя/твоя база», без маркетинга и воды.
3. Обязательные блоки:
   - `> [!problem]` — конкретная проблема в эксплуатации;
   - механика под капотом + копируемый код (`.NET 10`, PostgreSQL/MS SQL);
   - `> [!warning]` — частые ошибки в продакшене;
   - `> [!practice]` + `<details><summary>Показать разбор и решение</summary>` — практическая задача.
4. Проставляй перекрёстные `[[wikilinks]]` на смежные статьи (и обратные ссылки где уместно).
5. Указывай логотипы в `logos: [...]` из `tools/SiteBuilder/assets/logos/*.svg`.
6. Отмечай добавленную тему в `vault/roadmap.md`.

## Обязательная верификация перед коммитом
```powershell
dotnet run --project tools/SiteBuilder/SiteBuilder.csproj   # код 0, 0 битых wikilinks
dotnet test examples/LibraryExamples.slnx                   # все тесты зелёные
```
