# Stage 3.26 — надёжность старта и диагностика

> Исторический документ Stage 3.26. Запуск через `start.bat` и ключ `--console` более не актуальны: в Stage 3.28 используется `Start-Aether.vbs`, консольное подключение удалено.

## Проблема
Aether — `WinExe`: при сбое нет консольного вывода. После аварийного завершения маркер `.startup-in-progress` включал Safe Mode на следующих запусках. Пользователь видел «ничего не происходит».

## Что сделано

### Запуск
- Аргументы: `--console`, `--safe-mode`, `--normal-mode`
- `AETHER_CONSOLE=1` и `AETHER_FORCE_NORMAL=1`
- `boot.log` в `%LOCALAPPDATA%\Aether\`
- MessageBox при fatal/UI ошибках с путём к журналу
- Recovery window: Safe Mode, **Обычный режим**, сброс маркера, открытие логов/данных, tail `boot.log`

### Shell
- F5 — ручное сканирование библиотеки
- Esc — подтверждение выхода в Windows
- F1 — сохранить diagnostic-report в `%LOCALAPPDATA%\Aether\diagnostic-latest.txt`
- Health check при Loaded → `healthcheck-latest.txt`
- Устойчивее конструктор (XAML / tracker / monitor)

### `start.bat`
- Сборка приложения, затем solution
- Запуск с `--normal-mode --console`
- После выхода печатает tail `boot.log` и последнего `aether-*.log`

## Проверка на Windows
1. `start.bat` → окно Aether, статус с подсказками F5/Esc/F1
2. Убить процесс → следующий `start.bat` всё равно поднимает normal mode
3. Сломанный старт → recovery window, не тихий выход
4. F1 создаёт diagnostic-latest.txt без названий игр и путей установок

## Ограничения
Статическая проверка не заменяет реальный WPF runtime. WebView2 / GSMTC / PDH по-прежнему требуют Windows acceptance.
