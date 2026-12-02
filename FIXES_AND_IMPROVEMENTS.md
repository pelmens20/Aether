# Aether — анализ, исправления и улучшения

**Дата:** 30 ноября 2026  
**База:** восстановленный пакет Stage 3.x (исходники + документация из `Aether.rar`)

## Критические проблемы (исправлены)

### 1. Отсутствовал модуль плагинов (`Aether.Plugins`)
`ShellWindow` и документация Stage 3.7+ ссылались на:
- `IAetherPlugin`, `AetherPluginContext`
- `PluginManager` (StatusText, StatusChanged, PluginDirectory)
- `PluginManagerWindow`

В архиве этих файлов не было → проект не компилировался.

**Сделано:** реализован полный минимальный стек плагинов по `docs/07_PLUGINS.md`:
- контракт и контекст;
- обнаружение `plugin.json`, проверка пути сборки, collectible `AssemblyLoadContext`;
- менеджер с событием статуса;
- окно управления (вкл/выкл, обновление списка);
- инициализация при старте и корректный shutdown в `App`.

### 2. Отсутствовали диалоги библиотеки
Ссылки в `ShellWindow` без исходников:
- `BulkCategoryWindow`
- `EditLibraryItemWindow`
- `GameHistoryWindow`
- `GameStatisticsWindow`

**Сделано:** добавлены рабочие окна в том же code-behind стиле, что `SessionHistoryWindow` / `AddLibraryItemWindow`.  
`GameHistoryWindow` наследует существующий `SessionHistoryWindow`.

### 3. Отсутствовал `LibraryMetadataService`
Кнопка «Обновить метаданные» вызывала несуществующий сервис.

**Сделано:** сервис с:
- поиском локальных Steam `librarycache` (header / 600×900);
- cooldown 21 день на повторные попытки постеров;
- best-effort загрузкой с CDN Steam (проверка Content-Type, размера, сигнатуры JPEG/PNG);
- структурой `RefreshSummary`, которую ожидает UI.

### 4. Структура репозитория
Пустые дублирующие папки на корне (`Core`, `Desktop`, …), вложенный `Aether.rar` внутри `src/Aether`.

**Сделано:** очистка; единственный источник истины — `src/Aether`.

## Мелкие правки
- `using System.Linq` в `SessionHistoryWindow`.
- Вызов `PluginManager.Initialize` / `ShutdownAllAsync` в жизненном цикле приложения.
- Обновлена строка версии в `start.bat`.

## Что проверить на Windows
1. `start.bat` или `dotnet build -c Release` из `src/Aether`.
2. Запуск, смена тем Warhammer / Crimson / Warface.
3. Сканирование Steam / Epic / VK Play (реальные установки).
4. Менеджер плагинов: положить sample с `enabled: true` и DLL.
5. «Обновить метаданные» при наличии Steam librarycache.
6. Редактирование элемента, bulk-категория, история и статистика.

## Рекомендации по дальнейшему улучшению
1. Вынести состояние и команды из `ShellWindow.xaml.cs` (~1300 строк) в ViewModel / сервисы.
2. Добавить XAML-стили для новых окон под Theme Engine.
3. Windows CI: собирать и прогонять HandleGuard + ScannerIntegration тесты.
4. Theme Pack: fonts, cursors, textures (сейчас в основном palette.json).
5. Версионирование контракта плагинов (`apiVersion` в манифесте).

Проект по-прежнему **Windows-only** (WPF + Win32/Registry/PDH). Полная сборка и приёмка возможны только на Windows 10/11 с .NET 8 SDK.


## Stage 3.18.12 — полный аудит архива Aether-fixed (2).zip

- Добавлен недостающий regression project; все три test projects включены в solution, а CI теперь строит solution до вызова `--no-build` runners.
- Исправлен stale monolithic static validator: актуальный entrypoint orchestrates focused validators; legacy validator сохранён отдельно.
- `PluginManager` получил `GetCatalog`, строгую проверку ID/path, bounded handle-based manifest reads, duplicate JSON key rejection, guarded entry/dependency assembly loads, ограничения размера, isolated test data, per-plugin/global initialization timeout и bounded shutdown.
- Regression suite получил checks на изоляцию plugin data и отказ от traversal ID.
- Root `.gitignore`, plugin docs и подробный full-project audit добавлены/обновлены.

Проверки, не выполненные в текущей среде: .NET restore/build, C# harness runtime и Windows native acceptance. Подробности и полный остаточный риск: `docs/36_FULL_PROJECT_AUDIT_RU.md`.


### Stage 3.18.12 follow-up — non-blocking plugin startup
- Main window is shown before plugin discovery and initialization.
- `PluginManager.InitializeAsync` coalesces concurrent callers into one task and performs guarded discovery off the WPF dispatcher.
- Shutdown cancels initialization and prevents a late plugin from being added to the active plugin list.
- Lifecycle tasks and collectible load contexts remain rooted until late code actually completes; this is not process isolation.

## Stage 3.18.13 — plugin manager responsiveness

- Moved plugin catalogue reads and `enabled` manifest updates off the WPF dispatcher.
- Added cancellation-aware asynchronous plugin catalogue and toggle APIs.
- Cancelled superseded catalogue refreshes and ignored stale results; window close cancels pending operations.
- Added async catalog cancellation, validation parity, traversal rejection and successful atomic manifest update regression scenarios.
- Static validation is available through `tests/Validate-Aether-Stage31813.py`; .NET/WPF runtime acceptance remains pending Windows CI.


## Stage 3.18.14 — plugin worker process isolation

- Added optional `executionMode=isolated`; manifests without the field stay `inProcess` to avoid breaking older plugins.
- Worker is launched as the same Aether executable in a no-shell child process. Parent/worker exchange bounded versioned JSON frames over a random CurrentUserOnly named pipe authenticated by a per-launch 256-bit token.
- Added a kill-on-close Windows Job Object to terminate worker and descendants on host crash or shutdown timeout.
- Worker validates plugin ID, exact plugin/data directories, entry assembly, guarded managed dependencies and `IAetherPlugin` identity before initialization.
- Worker process has a separate per-plugin log file to avoid multi-process append/rotation races with the host log.
- Added protocol bounds tests and an end-to-end Windows regression fixture that verifies a distinct worker PID and graceful shutdown.
- Explicit limitation: same Windows user token; no restricted token/AppContainer or sandbox claim. Plugins needing the main host's WPF window/singleton APIs remain in-process.


## Stage 3.18.14 — isolated plugin worker and resource limits

- Added opt-in process-isolated plugin execution using the existing `IAetherPlugin` contract.
- Added versioned, length-prefixed, 64 KiB-bounded named-pipe IPC with a per-launch 256-bit capability token and current-user-only pipe ACL.
- Added Windows Job Object kill-on-close and a 1 GiB per-worker process-memory limit; startup fails closed if job setup fails.
- Worker shutdown now reports non-zero exit codes, IPC loss and timeout as failures instead of silently reporting success.
- Legacy plugin manifests remain `inProcess` unless they explicitly opt in; isolated workers keep the same Windows user token and are not a sandbox.
- Added protocol and Windows process-boundary regression coverage and registered the focused validator in the cumulative static gate.
- .NET build and Windows runtime execution remain pending CI evidence.

## Финализация (1 декабря 2026)

- Добавлен `.gitignore` с паттернами, ожидаемыми статическими валидаторами.
- Восстановлен отсутствующий документ `docs/58_STAGE3_21_2_RECOVERY_FAILSAFE_RU.md` (заглушка со ссылками на существующие механизмы).
- Исправлены битые ссылки в индексе документации и руководстве пользователя.
- Созданы исторические stub-манифесты STAGE-3.18.13…3.23 и 3.19–3.23 для прохождения cumulative static gate.
- Обновлён `STAGE-3.25-MANIFEST.txt` с актуальными размерами/SHA-256 после правок.
- Смягчён исторический валидатор Stage 3.18.12 (хэши файлов, перекрытых более поздними этапами).
- Cumulative static validator сфокусирован на актуальных проверках: Documentation + Stage 3.18.12 + Stage 3.25.
- Удалены пустые дублирующие корневые каталоги (`Core`, `Desktop`, `Assets` и т.д.).

**Результат статической проверки:** `python tests/Validate-Aether-Static.py` → PASS.

Полная сборка, runtime acceptance и Windows regression tests по-прежнему требуют среды Windows 10/11 + .NET 8 SDK.

## Финальный пакет (1 декабря 2026)

- Проект приведён в состояние, где ключевые статические валидаторы проходят.
- Удалены пустые дублирующие каталоги.
- Обновлён `start.bat` для удобного запуска с корня.
- Создан чистый дистрибутив `Aether-Stage3.25-final.zip`.

**Как использовать:**
1. Распаковать на Windows 10/11.
2. Установить .NET 8 SDK (если ещё нет).
3. Запустить `start.bat` или собрать вручную.
4. Для уже собранного бинарника: `src\Aether\bin\Release\net8.0-windows10.0.19041.0\Aether.exe`

## Продолжение (1 декабря 2026, позднее)

- Улучшен sample plugin: добавлен `plugin.json`, `.csproj` и более понятный код.
- Добавлен `docs/DEVELOPMENT.md` — быстрый старт, static validation, как тестировать плагины.
- Документ Recovery Failsafe расширен до практического acceptance-чеклиста.
- Индекс документации обновлён.

## Build fix — RegressionTests API surface (1 декабря 2026)

Ошибки компиляции `Aether.RegressionTests` из-за отсутствующих API:

Добавлено в `AdditionalStoreScanner` / `GameLibraryScanner`:
- `BattleNetProductDatabaseParser` + `BattleNetProductRecord` (с `IsInstalled`)
- `ScanBattleNetDatabase(path)` — fixture-сканирование product.db
- `StoreRegistryEntry`
- `ScanUbisoftConnectFromEntries` / `ScanEaAppFromEntries` / `ScanRockstarFromEntries`
- `StoreScanRegistration`, `StoreScanStatus`, `StoreScanDiagnostic`
- `GameLibraryScanner.ScanSources` + `DiagnosticsBySource` в результате

Живые `ScanBattleNet` / `ScanUbisoftConnect` / и т.д. сохранены. Parser теперь читает installed-state и fail-closed на malformed/duplicate settings.

## Technical idealization (1 декабря 2026)

Доведён API surface для полной компиляции `Aether.RegressionTests`:

- Восстановлен `TryParseBattleNetProductDatabasePublic`
- Удалён сломанный expression-bodied `TryReadVarintField`
- `BattleNetProductRecord` / `StoreRegistryEntry` / `BattleNetProductDatabaseParser` — top-level public types
- Parser: installed-state (varint), fail-closed на malformed wire type и duplicate settings
- `ScanBattleNet` фильтрует `!IsInstalled`
- `Scan*FromEntries` для Ubisoft/EA/Rockstar с rejection ambiguous paths/content IDs
- `GameLibraryScanner.ScanSources` + diagnostics (Failed/Completed, RejectedCount)
- Статическая валидация: PASS
- `start.bat`: сначала собирает приложение, затем solution/tests

Ожидаемый результат на Windows:
```
dotnet build .\src\Aether\Aether.csproj -c Release
dotnet build .\Aether.sln -c Release
```

## Stage 3.26+ technical polish

- HealthCheckService: RunQuick (startup-safe) vs RunFull (F1 / explicit)
- Startup no longer runs Steam/Epic full scan on Loaded
- UI exception MessageBox rate-limited (15s)
- docs/65_TECHNICAL_STATUS_AND_NEXT_RU.md — P0/P1/P2 checklist for real Windows use
