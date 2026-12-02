# Запуск, single-instance и безопасный режим

## Обычный запуск

В корне репозитория запустите `Start-Aether.vbs` либо выполните:

```powershell
dotnet restore .\Aether.sln
dotnet build .\Aether.sln -c Release --no-restore
dotnet run --project .\src\Aether\Aether.csproj -c Release --no-build
```

## Single-instance

Host захватывает named mutex `AetherShell_SingleInstance_v1`. Повторный запуск показывает уведомление и закрывает вторую копию, не загружая вторую библиотеку и не пытаясь управлять приоритетами процессов первого экземпляра. Mutex удерживается в поле App до выхода процесса. Если Windows не позволяет захватить mutex, Aether отменяет запуск: работа без гарантии единственного host могла бы привести к гонке за настройки, startup marker и rollback-журнал приоритетов.

## Startup marker и автоматический Safe Mode

Перед загрузкой shell `StartupRecoveryService.BeginStartup()` проверяет `%LOCALAPPDATA%\Aether\.startup-in-progress` и записывает маркер нового запуска. Если маркер уже присутствовал, предыдущий процесс не подтвердил здоровый shell startup и чистый выход. Aether автоматически использует Safe Mode.

Маркер удаляется только при выходе из процесса, если `ShellWindow.IsStartupHealthy == true`. Если shell не поднялся или пользователь закрыл окно восстановления без рабочего shell, маркер сохраняется.

## Команды

```powershell
# Принудительный Safe Mode
Aether.exe --safe-mode

# Однократный обычный запуск после обнаруженного прерванного запуска
Aether.exe --normal-mode
```

`--safe-mode` имеет приоритет, если оба аргумента переданы одновременно. Эти аргументы можно передать и через `dotnet run ... -- --safe-mode`.

Safe Mode оставляет библиотеку и основной shell, но отключает медиа-виджет, системный мониторинг, применение профилей и per-app governor; сканирование и дополнительные возможности недоступны. Он предназначен для восстановления оболочки и не является полноценным тестовым/диагностическим режимом всех интеграций.

## Окно восстановления

Если создание основного shell выбрасывает исключение, Aether показывает code-only `StartupRecoveryWindow`, не зависящее от основных theme resources. Оно позволяет открыть журнал, папку данных, скопировать исключение и запустить именно `ShellWindow(safeMode: true)`.

Журналы находятся в `%LOCALAPPDATA%\Aether\logs`. Каждый startup step пишет статус; неожиданные исключения пишутся с stack trace.

## Проверки

```powershell
python .\tests\Validate-Aether-Static.py
dotnet restore .\Aether.sln
dotnet build .\Aether.sln -c Release --no-restore
.\tests\Run-Aether-RegressionTests.ps1 -ProjectRoot . -Configuration Release
```

Это не заменяет ручную проверку обычного запуска, принудительного Safe Mode, `--normal-mode`, аварийного прерывания процесса и восстановления marker.
