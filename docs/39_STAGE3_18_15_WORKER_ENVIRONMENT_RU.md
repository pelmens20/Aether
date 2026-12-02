# Stage 3.18.15 — минимальное окружение изолированного worker

## Проблема

`ProcessStartInfo` по умолчанию наследует окружение родительского процесса. Для worker-процесса это означало передачу стороннему плагину произвольных переменных родительского приложения: секретов, `DOTNET_STARTUP_HOOKS`, profiler-переключателей `COR_*` / `CORECLR_*`, расширенного `PATH`, CI/test-переменных и пользовательских runtime overrides. Само по себе использование отдельного процесса не устраняет такую утечку.

## Реализовано

- Перед запуском worker коллекция `ProcessStartInfo.Environment` полностью очищается.
- Worker получает явный минимальный набор: `SystemRoot`, `WINDIR`, системный `PATH`, `COMSPEC`, `PATHEXT`, `OS`, `SystemDrive`, `USERNAME`, существующие каталоги профиля/данных и только абсолютные существующие `DOTNET_ROOT*`, а также значения из короткого списка допустимых .NET runtime policy (`DOTNET_ROLL_FORWARD`, `DOTNET_ROLL_FORWARD_TO_PRERELEASE`, `DOTNET_MULTILEVEL_LOOKUP`).
- `DOTNET_STARTUP_HOOKS`, `DOTNET_ADDITIONAL_DEPS`, `COR_*`, `CORECLR_*`, `COMPLUS_*`, произвольные `AETHER_*` и остальные переменные родителя не передаются.
- Одноразовый capability token передаётся явно; worker удаляет его из собственного окружения до загрузки plugin assembly.
- `AETHER_TEST_MODE` и `AETHER_TEST_DATA_DIRECTORY` передаются только как согласованная пара при явном `AETHER_TEST_MODE=1` и существующем абсолютном test root.
- Текущий каталог, `TEMP` и `TMP` направляются в `.worker-temp` внутри выделенного data directory плагина. Каталог создаётся и отвергает reparse point на самом каталоге.
- Добавлен отдельный Windows test harness, который проверяет отсутствие host secret / startup hook / profiler variables, минимальный PATH, test-mode allowlist, отказ от относительного или file-backed data directory и фактически запускает дочерний процесс с подготовленным `ProcessStartInfo`, проверяя переданные ему переменные.
- Windows CI запускает новый harness отдельным шагом; проект не включён в существующий solution, чтобы не изменять исторические solution manifest hashes.

## Ограничения

Это уменьшает случайную передачу секретов и нежелательных startup hooks, но **не является security sandbox**. Worker по-прежнему работает под тем же пользовательским Windows token и может читать доступные этому пользователю файлы/процессы. `PATH` минимизирован, но системные и application-directory DLL search semantics Windows остаются. Reparse-point проверка относится к конечным каталогу данных и `.worker-temp`, а не является полноценной handle-relative ACL sandbox для всех предков пути.

## Проверки

- Статический validator Stage 3.18.15.
- Windows-only `Aether.PluginWorker.Tests` проверяет фактическое содержимое `ProcessStartInfo.Environment` через внутренний helper.
- .NET runtime и Windows CI должны быть исполнены до релизного принятия; в среде подготовки .NET SDK отсутствует.
