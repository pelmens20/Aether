# Архитектура Aether — состояние Stage 3.21

## 1. Назначение и границы

Aether — полноэкранная WPF-оболочка поверх Windows, а не самостоятельная ОС. Она использует службы Windows для процессов, медиасеансов, телеметрии и файловой системы. Сама Windows продолжает отвечать за ядро, драйверы, безопасность, планирование потоков, звук, сеть и запуск сторонних программ.

Главный продуктовый сценарий намеренно узкий: библиотека игр, часы, темы, состояние ПК, GSMTC-управление Яндекс Музыкой и обратимое выборочное снижение приоритета фоновых EXE во время игры. Плагины и дополнительные страницы сохранены в исходниках, но необязательная инициализация плагинов не выполняется при обычном запуске.

## 2. Слои исходного кода

```text
Aether.sln
└── src/Aether (WPF host)
    ├── App.xaml(.cs)
    ├── Core/
    ├── Desktop/
    ├── Launcher/
    ├── Models/
    ├── Integrations/Music/
    ├── Services/
    ├── System/
    ├── Plugins/             legacy/optional worker path
    └── Themes/

Tests:
  tests/Aether.RegressionTests
  tests/Aether.HandleGuard.Tests
  src/Aether/tests/Aether.ScannerIntegration.Tests
  tests/Validate-Aether-*.py
```

### App и Core

`App.xaml.cs` управляет single-instance mutex, startup marker, командными аргументами и созданием главного окна. `SettingsService` загружает/нормализует пользовательский JSON и сохраняет его через временный файл/backup. `StartupRecoveryService` обнаруживает marker предыдущего запуска и помогает безопасно перейти в reduced-feature Safe Mode.

### Desktop

`ShellWindow` — WPF shell: категории, поиск, ручное добавление/сканирование, запуск, темы, профиль, мониторинг, governor и компактный музыкальный виджет. `BackgroundAppRulesWindow` выбирает работающие приложения текущего Windows-сеанса и сохраняет правила по полному EXE-пути.

### Launcher

`Launcher/` содержит отдельные адаптеры магазинов и общий путь сканирования. Сканирование в минимальном режиме инициируется пользователем. Импорт должен сохранять пользовательские поля и не объединять неоднозначные записи. Чтение локальных манифестов и каталогов ограничивается защитными helper-классами.

### Services

- `GameSessionTracker` подтверждает игровые процессы по PID, времени создания и пути; связывает потомков по process lineage для продолжения сессии.
- `GameProcessIdentity` и match resolvers исключают простое совпадение только по PID/имени.
- `ThemeService` меняет встроенные WPF resource values.
- `MediaSessionService` общается с Windows GSMTC.
- `StartupRecoveryService`, `LogService`, health/diagnostics обслуживают lifecycle и диагностику.

### System

`PerformanceService` получает системный CPU/RAM snapshot, best-effort GPU 3D/VRAM и применяет простые системные animation settings. В профиле Max он выдаёт priority lease только подтверждённому direct game EXE.

`ResourceGovernorService` — отдельный per-app механизм. Он действует только при явном opt-in, наличии выбранного правила и активной подтверждённой игровой сессии. Он не приостанавливает/не завершает процесс и не управляет power plan/affinity.

## 3. Основные потоки

### Host startup

```text
App.OnStartup
  -> plugin worker branch? (separate process lifecycle)
  -> acquire single-instance mutex
  -> StartupRecoveryService.BeginStartup
  -> determine Safe Mode / --normal-mode override
  -> SettingsService.Load + minimal-shell migration
  -> ThemeService (normal mode only)
  -> ShellWindow(safeMode: ...)
  -> OnLoaded startup steps
```

Маркер снимается при выходе только если `ShellWindow.IsStartupHealthy` подтверждён. Если shell не поднялся, marker остаётся для следующего безопасного старта.

### Game session / performance

```text
user launch action
  -> ProcessLaunchService / registered store URI
  -> GameSessionTracker observes candidate process set
  -> direct game root validated by install path or expected executable
  -> active session identity: PID + creation time
  -> verified game EXE may receive AboveNormal lease (Profile Max)
  -> ResourceGovernorService evaluates explicit background EXE rules
  -> leases restore original process priority when no longer owned
```

URI handler, installer/bootstrapper и произвольный потомок не повышаются только потому, что вернулись из `Process.Start` или связаны с деревом процессов.

### Media

```text
MusicPlayerControl
  -> MediaSessionService.InitializeAsync
  -> Windows GlobalSystemMediaTransportControlsSessionManager
  -> select active Yandex session
  -> render metadata / cover / timeline
  -> previous / play-pause / next commands
```

Это управление внешним медиасеансом, не воспроизведение видео в WebView.

## 4. Хранение

По умолчанию `%LOCALAPPDATA%\Aether`:

- `settings.json`, `.bak`, `.tmp` — состояние пользователя;
- `logs\` — ограниченные журналы;
- `resource-governor-leases.json` — ограниченный recovery journal приоритетов;
- `.startup-in-progress` — маркер жизненного цикла приложения.

Регрессионные тесты используют отдельный каталог через `AETHER_TEST_MODE=1` и `AETHER_TEST_DATA_DIRECTORY`.

## 5. Технологический стек

- .NET 8 Windows / WPF;
- `net8.0-windows10.0.19041.0`;
- C# с nullable reference types;
- Windows APIs/PDH/GSMTC для ограниченных системных интеграций;
- JSON для пользовательских настроек;
- Python focused validators и .NET regression harness.

WebView2 в проект Stage 3.21 ещё не включён. Подключать его нужно отдельным этапом вместе с навигационной политикой, пользовательским UI, хранением web profile и Windows runtime acceptance.

## 6. Архитектурные инварианты

1. Неизвестные процессы не меняются.
2. Процесс идентифицируется не одним PID или именем.
3. Все системные изменения по приоритету обратимы и ограничены условиями rollback.
4. Асинхронное сканирование не блокирует WPF Dispatcher.
5. Невозможность проверить путь/идентичность приводит к отказу от изменения, а не к догадке.
6. Ошибка необязательной интеграции не должна закрывать основную оболочку.
7. Статическая проверка не заменяет Windows build и runtime.

## Stage 3.24 — system-resource report lifecycle

`ShellWindow.RefreshMonitor()` already obtains a `PerformanceService.Snapshot` on the monitor cadence. When `GameSessionTracker` changes from no active game to a confirmed game session, the shell passes the latest pre-game snapshot and the first in-game snapshot to `GamePerformanceReportService`. Further samples are appended while any tracked session remains active; when the final session ends, the report is completed and made available for manual CSV export.

The recorder is deliberately bounded (1800 samples per session, five completed sessions in memory). It stores system-level CPU/RAM/GPU 3D/VRAM data and timestamps, but no game title, executable path, PID, process name or user identity. It is not an FPS, frametime or 1% lows recorder.
