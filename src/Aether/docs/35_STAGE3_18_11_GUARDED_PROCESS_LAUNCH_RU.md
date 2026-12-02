# Stage 3.18.11 — запуск EXE под удерживаемым native handle lease

## Цель

Закрыть расхождение между проверкой PE-файла и последующим запуском по пути. Ранее `AdditionalStoreHandleGuard.GuardedExecutableLease` удерживал файловый объект во время проверки и формирования DTO, но основной WPF launch path позднее выполнял `Process.Start(path)` без повторной защищённой проверки.

## Реализовано

- Добавлен `ProcessLaunchService.TryStartGuardedExecutable` с двумя вариантами аргументов: совместимая строка и `IReadOnlyList<string>` с отдельными аргументами.
- Перед прямым запуском путь должен быть абсолютным `.exe`; файл повторно открывается через `AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory`, который проверяет PE и удерживает final-file / ancestor handles.
- Режим старта теперь задаётся вызывающим адаптером. Основной WPF launch path и legacy `ProcessLaunchService.Launch` сохраняют `UseShellExecute=true`, чтобы не потерять прежнее UAC/elevation поведение игр; `AppLauncher` и music controller сохраняют `UseShellExecute=false` и структурированные аргументы.
- В обоих режимах вызов `Process.Start` выполняется до освобождения lease. Для `UseShellExecute=false` это прямой `CreateProcess`; для `true` используется Windows ShellExecuteEx-маршрут, но `.exe` image path и его файловый объект остаются заперты на весь синхронный вызов.
- `Process.Start` вызывается внутри области `using (GuardedExecutableLease)`. Native file handle открыт без `FILE_SHARE_WRITE` и `FILE_SHARE_DELETE`; пока lease жив, совместимый новый writer/delete/rename handle не может заменить объект по проверенному пути.
- После возврата `Process.Start` lease освобождается: Windows уже синхронно открыл image для нового процесса. Проверка не применяется к URI / protocol handlers.
- Основной `ShellWindow.LaunchItem`, legacy `ProcessLaunchService.Launch`, `AppLauncher.TryStart` и `MusicWidgetService.TryStart` используют общий guarded path для прямых `.exe` запусков.
- Сохранён shell-association fallback для не-EXE targets (например, ярлыков/файловых ассоциаций). Этот путь не заявляется как handle-pinned.
- Дублированная запись ошибки в `ShellWindow` удалена.

## Регрессионное покрытие

Добавлен Windows-only сценарий, который:

1. Копирует системный `whoami.exe` в изолированную временную папку.
2. Внутри injectable process-starter seam пытается открыть проверяемый EXE на запись и переименовать его — оба действия должны быть заблокированы активным lease.
3. Запускает тот же путь реальным `Process.Start` с `UseShellExecute=false` до выхода из lease.
4. Ожидает завершения дочернего процесса и проверяет код возврата 0.
5. Проверяет, что попытка изменить `ProcessStartInfo.FileName` после получения lease блокируется до вызова process starter.

Добавлен `Validate-Aether-Stage31811.py`, который проверяет вызов нового helper-а из WPF/AppLauncher/music controller, удержание lease вокруг starter, тип и полноту путей, CI filters, project XML и C# lexical tokenization.

## Ограничения / точность гарантии

- Lease блокирует новые записи/удаления и переименование во время синхронного `Process.Start`; тест Windows CI проверяет эти блокировки непосредственно во время вызова process starter.
- Это не Authenticode/publisher verification. PE structure validation доказывает только структурную пригодность файла, не издателя и не отсутствие вредоносного кода.
- URI/protocol запуск (Steam, Epic, Battle.net, Ubisoft и HTTP(S)) обрабатывается отдельно и не получает гарантию pinning исполняемого файла лаунчера.
- Непосредственные non-EXE shell associations/shortcuts сохраняют прежний ShellExecute fallback и не входят в гарантию.
- URI/protocol handlers могут запускать другие процессы; их image identity не привязывается к Aether lease. Для прямого `.exe` ShellExecute-режима lease удерживается лишь до возврата Windows shell API.
- Реальный Windows child-process harness, WPF Release build и native handle acceptance не выполнялись в Linux authoring environment без .NET SDK; их запускает добавленный workflow на Windows при push/ручном запуске.

## Проверки authoring environment

- Stage 3.18.10 cumulative static validator.
- Stage 3.18.11 focused static validator.
- Python `py_compile`.
- Pygments C# lexical token scan по всем изменённым C# файлам.
- XML parsing проектов; YAML parsing GitHub Actions workflow.
- `git diff --check`, чистое применение PATCH, ZIP CRC и проверка payload hashes.

Эти проверки не заменяют `dotnet restore/build` или исполнение Windows harness.

## Windows acceptance

```powershell
python .\tests\Validate-Aether-Stage31810.py
python .\tests\Validate-Aether-Stage31811.py
.\tests\Run-Aether-ScannerIntegrationTests.ps1 -Configuration Release
dotnet restore .\Aether.csproj
dotnet build .\Aether.csproj --configuration Release --no-restore
```
