# Руководство разработчика Aether

**База:** Stage 3.24 · **Target framework:** `net8.0-windows10.0.19041.0` · **UI:** WPF · **Язык:** C#

## 1. Структура репозитория

```text
Aether.sln
src/Aether/
  App.xaml(.cs)                 точка входа WPF, mutex, recovery marker
  Core/                         настройки и операции с библиотекой
  Desktop/                      ShellWindow и диалоги
  Integrations/Music/            Windows GSMTC и UI-контрол
  Launcher/                      сканеры магазинов, безопасное чтение и запуск
  Models/                        view-model библиотечных записей
  Plugins/                       сохранённая инфраструктура плагинов/worker
  Services/                      игровые сессии, темы, диагностика, процессы
  System/                        системные метрики и приоритеты
  Themes/                        ресурсы трёх встроенных тем

tests/
  Aether.RegressionTests/         Windows regression harness
  Aether.HandleGuard.Tests/       portable/native handle guard tests
  Validate-Aether-*.py            статические контракты и manifest validators
  Invoke-AetherDoctor.ps1         restore/build/validation orchestration
  Run-Aether-RegressionTests.ps1  изолированный Windows regression runner
```

## 2. Основные компоненты

| Компонент | Ответственность |
|---|---|
| `App.xaml.cs` | Однократный запуск, single-instance mutex, startup marker, safe-mode routing |
| `SettingsService` | Нормализация JSON, транзакционное сохранение, backup и восстановление |
| `ShellWindow` | Главное окно, навигация библиотеки, мониторинг, запуск игровых сессий |
| `GameLibraryScanner` / store scanners | Обнаружение игр по локальным источникам магазинов |
| `GameSessionTracker` | Подтверждение игровых процессов, сессии и lifecycle |
| `PerformanceService` | CPU/RAM/GPU snapshot и профиль производительности |
| `ResourceGovernorService` | Точные пользовательские правила изменения CPU priority и rollback leases |
| `MediaSessionService` | Выбор Windows GSMTC-сессии Яндекс Музыки и команды управления |
| `ThemeService` | Три встроенные цветовые палитры и optional cursor asset |
| `LogService` | Ограниченные дневные журналы и retention |
| `StartupRecoveryService` | Маркер `.startup-in-progress` и переход к safe mode после прерванного запуска |

## 3. Потоки жизненного цикла

### Запуск приложения

1. `App.OnStartup` распознаёт worker command line и отделяет worker от host startup.
2. Host получает single-instance mutex.
3. `StartupRecoveryService.BeginStartup()` проверяет старый маркер и пишет маркер текущего запуска.
4. Если предыдущий запуск не подтвердил чистое завершение, shell запускается в safe mode, если пользователь явно не передал `--normal-mode`.
5. Загружаются настройки; миграция отключает устаревшие широкие режимы.
6. Создаётся `ShellWindow`; безопасный запуск не включает темы/медиа/мониторинг и governor.
7. Маркер удаляется только если `ShellWindow.IsStartupHealthy` был подтверждён к моменту выхода.

### Игровой запуск и boost

```text
ShellWindow launch command
  -> ProcessLaunchService / URI handler
  -> GameSessionTracker scans process identity
  -> PID + creation time + executable path + session ID
  -> verified game root / descendants
  -> PerformanceService may apply AboveNormal to verified direct game EXE
  -> ResourceGovernorService evaluates exact user-selected background EXE paths
  -> leases preserve original priority and restore on session end/release
```

Потомки могут продлевать жизнь игровой сессии, но сами не получают игровой boost только потому, что являются потомками. Не вводите эвристику по одному имени процесса.

### Фоновое правило

`BackgroundProcessRuleDto` хранит `ProcessName`, канонический `ExecutablePath` и `Action` (`belownormal` / `keep`). Идентичность определяется полным путём EXE. Неизвестное приложение не меняется. Защищённые имена имеют жёсткий запрет на `BelowNormal`.

Перед изменением процесс должен пройти проверки текущего интерактивного Windows Session ID, PID/creation time/path, процесса-игры и текущего приоритета. Журнал восстановления ограничен по размеру/числу записей. Lease хранит исходный `Process` handle. Не меняйте правила rollback на PID-only.

## 4. Конфигурация и пользовательские данные

`SettingsService.AppDir` по умолчанию указывает на `%LOCALAPPDATA%\Aether`. В регрессионном тесте путь меняется только при одновременном `AETHER_TEST_MODE=1` и `AETHER_TEST_DATA_DIRECTORY`.

Не используйте тестовые переменные в production launcher. Любые новые пользовательские поля добавляйте в `AppSettings`, задавайте безопасные defaults и нормализуйте в `SettingsService.Normalize`. Миграция должна сохранять старые значения, если они всё ещё совместимы, и не удалять библиотеку/историю.

## 5. Правила изменения исходников

- Слой WPF отвечает за ввод/отображение; операции перечисления процессов и файлов не должны блокировать Dispatcher.
- Для асинхронных задач используйте `CancellationToken`, ограничивайте размер/время операций и обрабатывайте закрытие окна.
- Любое изменение чужого процесса должно иметь точную идентичность, opt-in, recovery lease и проверку безопасного rollback.
- Не выполняйте `SuspendThread`, `NtSuspendProcess`, `TerminateProcess` или завершение фоновых приложений как метод «ускорения».
- Не повышайте приоритет launcher/URI handler вместо подтверждённого игрового EXE.
- Сканеры магазинов должны использовать guards из `Launcher/` и не обходить проверку reparse points/ограничения размера.
- WebView2 реализован в `Desktop/VideoMiniPlayerWindow`; навигацию ограничивайте HTTP/HTTPS, запрещайте внешние URI-схемы, popup windows, permissions и downloads. Не обещайте совместимость с каждым сайтом: проверяйте DRM, embedding и HTML5 video control на Windows. Runtime acceptance остаётся отдельной задачей.

## 6. Сборка и тестирование

Из корня репозитория, в PowerShell:

```powershell
dotnet restore .\Aether.sln
dotnet build .\Aether.sln -c Release --no-restore
python .\tests\Validate-Aether-Static.py
python -m compileall -q .\tests
.\tests\Run-Aether-RegressionTests.ps1 -ProjectRoot . -Configuration Release
```

Дополнительная orchestration-команда:

```powershell
.\tests\Invoke-AetherDoctor.ps1 -Build -RunRegressionTests
```

`Invoke-AetherDoctor.ps1 -RunSmokeTest` в текущем дереве требует отдельный `tests/Validate-Aether.ps1`; если этого файла нет, smoke test не запускать и не считать успешным. Переносимый handle-guard и scanner integration тесты запускаются отдельными runner-скриптами, описанными в [Release checklist](56_RELEASE_CHECKLIST_RU.md).

Статические Python-проверки не заменяют C# build, WPF startup, Windows API runtime и проверку реальных игровых процессов.

## 7. Безопасный режим и startup marker

`StartupRecoveryService.BeginStartup()` должен вызываться только после захвата single-instance mutex. Первый запуск без маркера возвращает `false`, прерванный предыдущий запуск — `true`; затем marker перезаписывается данными нового запуска. `MarkCleanShutdown()` вызывается только после здорового shell startup.

Команды `--safe-mode` и `--normal-mode` взаимоисключаются по смыслу: `--safe-mode` имеет приоритет. Не делайте safe-mode зависимым от загрузки ресурсов темы, медиа, GPU counters или governor.

## 8. Документация и manifest

Каждый stage добавляет документ на русском, конкретный scope, ограничения, проверки и manifest с размером/ SHA-256 изменённых файлов. Manifest self-reference должен записывать точный размер и специальную строку `SHA-256 omitted (self-reference)`. Более поздний manifest может переопределять checksum общего файла; исторические валидаторы должны разрешать такие overrides и продолжать проверять неизменённые исторические файлы.

Навигация по проекту находится в [docs/00_README.md](00_README.md). Пользовательский и продуктовый контекст — в [руководстве пользователя](51_USER_GUIDE_RU.md) и [описании продукта](../README.md).

## Визуальные пакеты (Stage 3.24)

`ThemeService` выбирает пакет только из allowlist `warhammer`, `crimson`, `warface`. Приоритет источников: `%LOCALAPPDATA%\Aether\Themes\<Name>\palette.json`, затем `AppContext.BaseDirectory\Themes\<Name>\palette.json`, затем безопасная резервная модель в коде. Чтение ограничено 32 КиБ. JSON десериализуется с запретом неизвестных свойств, проверяются schemaVersion, ID, HEX-цвета, allowlist шрифтов, допустимые варианты поверхности и числовые диапазоны.

Пакеты являются данными и не должны превращаться в механизм выполнения кода. Не добавляйте загрузку XAML, DLL, скриптов, URI или произвольных путей. Применение выполняется через именованные WPF resources, которые используют DynamicResource в ShellWindow, MusicPlayerControl и VideoMiniPlayerWindow. При изменении схемы обновляйте тест `Validate-Aether-Stage323.py` и пользовательскую документацию одновременно.

## Запись отчётов производительности

`GamePerformanceReportService` получает `PerformanceService.Snapshot` от `ShellWindow` при переходах жизненного цикла `GameSessionTracker`. Буфер ограничен пятью отчётами по 1800 точек каждый. Экспорт CSV выполняется вручную, с инвариантным числовым форматом и атомарной записью через временный файл в целевом каталоге. В отчёт намеренно не входят игровые идентификаторы, пути, PID и имена процессов. CSV добавляет четыре baseline-relative delta-столбца для CPU, RAM, GPU 3D и VRAM; отсутствие baseline или optional GPU-счётчика отображается пустым значением, а не нулём. См. [Stage 3.24](61_STAGE3_24_PERFORMANCE_REPORTS_RU.md) и [Stage 3.25](63_STAGE3_25_BASELINE_DELTAS_RU.md).

## Stage 3.24 — XAML compatibility and performance reports

`App.xaml` is compiled by the WPF BAML pipeline. CLR primitive resources must use the XAML 2006 vocabulary supported by WPF markup compilation: `xmlns:sys="clr-namespace:System;assembly=mscorlib"` and `<sys:Double>`, not the XAML 2009 `<x:Double>` element.

`GamePerformanceReportService` receives `PerformanceService.Snapshot` from `ShellWindow` on confirmed `GameSessionTracker` transitions. The active buffer is capped at 1800 samples; only five completed reports are retained. The pre-game baseline is retained during truncation. CSV export is user-initiated, uses invariant numeric formatting and a same-directory temporary file followed by an atomic move. It intentionally excludes game identities, paths, PIDs and process names. Reports exist only in memory until export; unexported reports are lost at application exit. CSV also adds baseline-relative deltas for CPU, RAM, GPU 3D and VRAM. Missing baseline or optional GPU counters remain blank rather than being represented as zero. See [Stage 3.24 report guide](61_STAGE3_24_PERFORMANCE_REPORTS_RU.md) and [Stage 3.25 baseline deltas](63_STAGE3_25_BASELINE_DELTAS_RU.md).
