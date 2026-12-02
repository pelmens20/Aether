# Stage 3.11 — автоматизация сборки и границы process lineage

## Цель

Сделать приёмку Aether воспроизводимой на Windows и закрыть граничные случаи resolver-а цепочки процессов. Этот этап не заявляет, что Windows-сборка уже выполнена: он добавляет автоматизированный путь для её запуска и фиксации результата.

## Изменения resolver-а

- Вычисление нижней границы времени запуска теперь насыщается значением `DateTime.MinValue`, если вычитание допуска clock skew могло бы выйти за диапазон `DateTime`.
- Регрессионное покрытие проверяет минимальную UTC-дату, циклический синтетический граф, повторяющийся PID родителя, отрицательный clock skew и недопустимые лимиты обхода.
- Циклы ограничиваются множеством уже посещённых `GameProcessIdentity`; повторное посещение того же экземпляра процесса не создаёт бесконечный обход.

## Regression runner

`tests/Run-Aether-RegressionTests.ps1` теперь разделяет три операции:

1. `dotnet restore` проекта regression tests (по умолчанию).
2. Чистая сборка `dotnet build --no-restore --no-incremental` (по умолчанию).
3. Отдельный запуск готового исполняемого harness через `dotnet run --no-build --no-restore`.

Параметр `-NoBuild` пропускает restore/build, если решение уже собрано. Отчёт сохраняется в `.aether-reports` и содержит вывод каждого шага и код завершения. Harness использует отдельный временный каталог данных и не обращается к пользовательскому `%LOCALAPPDATA%\Aether`.

## Aether Doctor

`tests/Invoke-AetherDoctor.ps1 -Build` теперь восстанавливает и собирает `Aether.sln`, то есть приложение и регрессионный проект. При совместном использовании `-RunRegressionTests` Doctor запускает собранный harness с `-NoBuild`, не повторяя компиляцию.

Примеры на Windows:

```powershell
.\tests\Invoke-AetherDoctor.ps1 -Build
.\tests\Invoke-AetherDoctor.ps1 -Build -RunRegressionTests
.\tests\Invoke-AetherDoctor.ps1 -Build -RunRegressionTests -RunSmokeTest
```

Последняя команда рассчитана на интерактивный рабочий стол Windows: hosted CI не запускает GUI smoke-test.

## Windows CI

`.github/workflows/windows-ci.yml` запускается при push, pull request и вручную. Он:

- устанавливает .NET 8 SDK и Python;
- запускает статический валидатор;
- восстанавливает `Aether.sln`;
- собирает Release-конфигурацию без повторного restore;
- выполняет изолированный regression harness без повторной сборки;
- загружает `.aether-reports/*.log` как артефакт на 14 дней.

Workflow не выполняет интерактивный WPF smoke-test, потому что для него нужна интерактивная desktop-сессия.

## Проверки в среде разработки

Локально выполнены:

- Python `py_compile` для статического валидатора;
- статическая проверка XML/XAML, обработчиков, C# delimiters, JSON и feature invariants;
- синтаксическая проверка PowerShell delimiter balance через Pygments;
- разбор YAML workflow;
- `git diff --check`;
- проверка чистого применения PATCH к Stage 3.10 и побайтовое сравнение payload.

Не выполнены:

- `dotnet restore` и `dotnet build` — `dotnet` отсутствует в среде разработки;
- выполнение Windows regression harness;
- WPF runtime/smoke-test;
- запуск hosted GitHub Actions — требует публикации ветки в GitHub.

Статический PASS не должен трактоваться как успешная компиляция или Windows runtime acceptance.
