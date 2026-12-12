---
title: "Helm Charts vs Kustomize: управление конфигами dev / stage / prod в OpenShift и K8s"
short_title: "Helm vs Kustomize"
section: "07-devops"
order: 5
level: "Middle+"
read_time: "6 мин"
logos: ["kubernetes", "openshift", "azuredevops"]
tags: ["helm", "kustomize", "kubernetes", "openshift", "gitops", "devops"]
summary: "Как не копировать YAML-манифесты под каждое окружение, в чём разница между шаблонизацией в Helm и патчами в Kustomize и как не поломать деплой."
---

> [!problem] Боль в продакшене
> У твоего сервиса есть 3 контура в [[openshift-kubernetes|OpenShift]]: `dev`, `stage` и `prod`. Кто-то просто скопировал `deployment.yaml`, `service.yaml` и `route.yaml` в 3 папки. Через полгода в `prod` добавили `preStop` и новые лимиты памяти, в `stage` забыли, а в `dev` вообще сломались имена переменных окружения — контуры разъехались и перестали быть воспроизводимыми!

## Два стандарта управления YAML в Kubernetes и OpenShift

### 1. Helm («Пакетный менеджер + Go-шаблоны»)
**Идея:** вы описываете манифесты с переменными `{{ .Values.replicas }}`, а отличия окружений держите в компактных файлах `values-dev.yaml`, `values-prod.yaml`.

```yaml
# charts/orders-api/templates/deployment.yaml
spec:
  replicas: {{ .Values.replicaCount }}
  template:
    spec:
      containers:
        - name: orders-api
          image: "{{ .Values.image.repository }}:{{ .Values.image.tag }}"
          resources:
            {{- toYaml .Values.resources | nindent 12 }}
```

```yaml
# values-prod.yaml (только отличия для прода!)
replicaCount: 4
image:
  tag: "1.4.2"
resources:
  requests: { cpu: "200m", memory: "256Mi" }
  limits:   { cpu: "1000m", memory: "1Gi" }
```

Деплой из [[azure-pipelines-yaml|Azure Pipelines]]:
```bash
# --atomic автоматически откатит релиз, если поды не прошли readinessProbe за 3 минуты!
helm upgrade --install orders-api ./charts/orders-api \
  -n shop-prod \
  -f ./charts/orders-api/values-prod.yaml \
  --set image.tag=$(Build.BuildId) \
  --atomic --timeout 3m
```

### 2. Kustomize («Чистый YAML + наложения (Overlays), встроен в `kubectl` и `oc`!»)
**Идея:** никаких `{{ if ... }}` и сломанных отступов Go-шаблонов! В папке `base/` лежат валидные базовые YAML-файлы, а в `overlays/dev/` и `overlays/prod/` — только небольшие **патчи**, меняющие нужное поле:

```text
k8s/
├── base/
│   ├── kustomization.yaml
│   ├── deployment.yaml
│   └── service.yaml
└── overlays/
    ├── dev/
    │   └── kustomization.yaml   # replicas: 1, ASPNETCORE_ENVIRONMENT=Development
    └── prod/
        ├── kustomization.yaml   # replicas: 4, новый tag образа + patch-resources.yaml
        └── patch-resources.yaml
```

```yaml
# k8s/overlays/prod/kustomization.yaml
apiVersion: kustomize.config.k8s.io/v1beta1
kind: Kustomization
resources:
  - ../../base
images:
  - name: registry.corp.local/shop/orders-api
    newTag: "1.4.2"
replicas:
  - name: orders-api
    count: 4
patches:
  - path: patch-resources.yaml
```

Применение одной встроенной командой (`-k` работает и в `kubectl`, и в `oc` без установки доп. утилит!):
```bash
oc apply -k k8s/overlays/prod/
```

## Сравнение: что выбрать для .NET-микросервисов

| Критерий | Helm | Kustomize |
| :--- | :--- | :--- |
| **Установка чужого софта (Postgres, RabbitMQ, Prometheus, Grafana)** | **Безальтернативный стандарт** (готовые чарты!) | Неудобно |
| **Свои .NET-микросервисы (типовые 15 сервисов)** | Отлично через 1 общий библиотечный чарт компании | Отлично для 1–5 сервисов: чистый YAML, нет боли отступов `nindent` |
| **История релизов и откат (`rollback`)** | Встроен (`helm history`, `helm rollback orders-api 3`) | Нет (откат делается через `git revert` + GitOps / ArgoCD!) |
| **Обязательная проверка перед деплоем** | `helm template ...` + `helm lint` | `kubectl kustomize overlays/prod/` |

> [!warning] Три опасные грабли Helm и Kustomize в проде
> 1. **Секреты в `values-prod.yaml` в Git:** НИКОГДА не коммитьте пароли БД и токены в `values.yaml`! Используйте **External Secrets Operator** (тянет из Vault / Azure Key Vault), **Sealed Secrets** или секреты из [[azure-pipelines-yaml|Variable Groups]]!
> 2. **ConfigMap обновился, а поды НЕ перезапустились!** Kubernetes не перезапускает поды при изменении `ConfigMap` (если данные проброшены через `envFrom`)!
>    - В **Kustomize** используйте `configMapGenerator` (автоматически добавляет хэш к имени `ConfigMap` → форсит RollingUpdate!).
>    - В **Helm** добавьте в `template.metadata.annotations` строчку `checksum/config: {{ include (print $.Template.BasePath "/configmap.yaml") . | sha256sum }}`!
> 3. **Деплой без `--atomic` / `oc rollout status`:** пайплайн позеленеет, хотя новые поды висят в `CrashLoopBackOff`!

## Практическое задание

> [!practice] Задача
> Вы обновили таймаут в `ConfigMap` для ASP.NET Core (проброшен в под через `envFrom: configMapRef`) и накатили Helm-релиз. `helm upgrade` прошёл успешно, но приложение всё ещё работает со **старым** значением переменной окружения! Почему так вышло и как сделать, чтобы при изменении `ConfigMap` OpenShift сам делал плавный RollingUpdate подов?

<details>
<summary>Показать разбор и решение</summary>

Потому что `Deployment.spec.template` не изменился (тег образа и env-ссылка остались теми же), а переменные окружения процесса читаются только в момент старта контейнера!

**Решение в Helm:** добавить аннотацию с SHA-256 хэшем `configmap.yaml` внутрь `spec.template.metadata.annotations` у `Deployment`:
```yaml
spec:
  template:
    metadata:
      annotations:
        checksum/config: {{ include (print $.Template.BasePath "/configmap.yaml") . | sha256sum }}
```
Как только изменится хоть один символ в `ConfigMap`, изменится хэш в шаблоне пода → OpenShift/K8s автоматически запустит безопасный `RollingUpdate`!
</details>
