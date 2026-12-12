---
title: "Azure DevOps Pipelines (YAML): Stages, Jobs, Templates, кэш и деплой .NET"
short_title: "Azure Pipelines YAML"
section: "07-devops"
order: 3
level: "Middle+"
read_time: "6 мин"
logos: ["azuredevops", "docker", "dotnet"]
tags: ["azure-pipelines", "ci-cd", "yaml", "devops", "dotnet"]
summary: "Иерархия Azure Pipelines (Stage → Job → Step), переиспользуемые Templates, секреты через Variable Groups и типовой пайплайн сборки .NET + Docker."
---

> [!problem] Боль в продакшене
> В компании 15 микросервисов на .NET, и в каждом репозитории скопирован гигантский `azure-pipelines.yml` на 250 строк. Когда обновили .NET 8 → .NET 10 или сменили адрес корпоративного Docker Registry, пришлось править **15 разных файлов вручную**. При этом на каждый PR сборка крутится 12 минут, потому что NuGet не кэшируется, а тесты не публикуют отчёты в UI Azure DevOps.

## Анатомия Azure Pipeline: 4 уровня иерархии

```text
Pipeline (azure-pipelines.yml)
 └── Stage ("BuildAndTest", "DeployDev", "DeployProd")  ← логические фазы + ручные Approvals!
      └── Job (обычный или deployment job на Agent Pool) ← выполняется на ОДНОЙ VM/агенте
           └── Step (task@N, script, pwsh, bash)         ← последовательные команды
```

- **Разные `Job` могут запускаться на разных машинах** → файловая система между ними **не сохраняется**! Передавайте результаты (собранные файлы, манифесты) через **`PublishPipelineArtifact`** / **`DownloadPipelineArtifact`**.
- **`deployment` Job + `environment: 'prod'`:** позволяет в UI Azure DevOps повесить **Manual Approval** (подтверждение тимлидом перед выкаткой на прод!) и видеть историю релизов по окружениям.

## Типовой боевой `azure-pipelines.yml` для .NET 10 + Docker

Полный файл с комментариями лежит в `infra/04-openshift-k8s/azure-pipelines.yml`. Вот его ядро:

```yaml
trigger:
  branches:
    include: [main]

pr:
  branches:
    include: [main]

pool:
  vmImage: 'ubuntu-latest' # или свой корпоративный self-hosted pool: name: 'Corp-Linux-Agents'

variables:
  - group: 'orders-prod-secrets'        # секреты из Azure Library (НЕ хардкодить в YAML!)
  - name: NUGET_PACKAGES
    value: $(Pipeline.Workspace)/.nuget/packages

stages:
  - stage: BuildAndTest
    displayName: 'Build, Unit & Integration Tests'
    jobs:
      - job: Build
        steps:
          - task: UseDotNet@2
            inputs:
              packageType: 'sdk'
              version: '10.0.x'

          # Кэшируем NuGet по хэшу .csproj / packages.lock.json!
          - task: Cache@2
            displayName: 'Cache NuGet packages'
            inputs:
              key: 'nuget | "$(Agent.OS)" | **/*.csproj'
              path: '$(NUGET_PACKAGES)'

          - script: dotnet build --configuration Release
            displayName: 'Build solution'

          # --logger trx позволяет красиво показать тесты прямо во вкладке Tests в Azure DevOps!
          - script: dotnet test --no-build -c Release --logger "trx;LogFileName=results.trx"
            displayName: 'Run xUnit & bUnit tests'

          - task: PublishTestResults@2
            condition: always() # публиковать даже если тесты упали!
            inputs:
              testResultsFormat: 'VSTest'
              testResultsFiles: '**/*.trx'

  - stage: DockerAndDeploy
    dependsOn: BuildAndTest
    # Деплоим ТОЛЬКО из main, но НЕ на Pull Request-ах!
    condition: and(succeeded(), eq(variables['Build.SourceBranch'], 'refs/heads/main'))
    jobs:
      - deployment: DeployToOpenShift
        environment: 'production'
        strategy:
          runOnce:
            deploy:
              steps:
                - script: |
                    docker build -t registry.corp.local/orders-api:$(Build.BuildId) .
                    docker push registry.corp.local/orders-api:$(Build.BuildId)
                  displayName: 'Build & Push Docker image'
                - script: |
                    oc set image deployment/orders-api orders-api=registry.corp.local/orders-api:$(Build.BuildId)
                    oc rollout status deployment/orders-api --timeout=180s
                  displayName: 'Rollout to OpenShift'
```

## Главное оружие против копипасты: YAML Templates

Вынесите общие шаги (сборка .NET, прогон [[testing-xunit-testcontainers|тестов]], сборка [[docker-for-dotnet|Docker-образа]]) в отдельный репозиторий `devops-templates`:

```yaml
resources:
  repositories:
    - repository: templates
      type: git
      name: Platform/devops-templates
      ref: refs/tags/v2.1 # всегда фиксируйте версию тегом, не main!

extends:
  template: pipelines/dotnet-service.yml@templates
  parameters:
    serviceName: 'orders-api'
    dotnetVersion: '10.0.x'
```

> [!warning] Три частые ошибки в Azure Pipelines
> 1. **Секретные переменные НЕ передаются в `script` автоматически!** Если в `Variable Group` переменная помечена замочком (Secret), Azure скроет её от bash/pwsh, пока ты явно не пробросишь её через блок `env: DB_PASS: $(DbPassword)`.
> 2. **Забытый `condition: always()` на `PublishTestResults@2`:** если тест упал на предыдущем шаге, шаг публикации отчёта по умолчанию пропустится, и в UI будет пусто — придётся рыться в сырой консоли!
> 3. **Деплой тега `:latest` вместо `:$(Build.BuildId)` / `:$(Build.SourceVersion)`:** в [[openshift-kubernetes|OpenShift/K8s]] невозможно сделать откат (rollback) и понять, какой именно коммит крутится в проде, если образ всегда называется `:latest`!

## Практическое задание

> [!practice] Задача
> В твоём `azure-pipelines.yml` есть переменная-секрет `OPENSHIFT_TOKEN` из Variable Group. Ты пишешь:
> ```yaml
> - script: oc login --token=$OPENSHIFT_TOKEN https://api.ocp.corp:6443
> ```
> Пайплайн падает с ошибкой «токен пустой». Почему так произошло и как исправить безопасно (не светя токен в логах)?

<details>
<summary>Показать разбор и решение</summary>

Azure Pipelines намеренно **не экспортирует секретные переменные** в окружение дочерних скриптов автоматически (защита от случайной утечки через `env` или сторонний инструмент).

**Безопасное исправление — явный блок `env:`** (при этом Azure автоматически замаскирует значение звёздочками `***`, если оно случайно попадёт в `stdout`):
```yaml
- script: oc login --token="$OC_TOKEN" https://api.ocp.corp:6443
  displayName: 'Login to OpenShift'
  env:
    OC_TOKEN: $(OPENSHIFT_TOKEN)
```
</details>
