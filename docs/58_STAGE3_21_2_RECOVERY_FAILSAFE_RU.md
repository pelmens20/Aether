# Stage 3.21.2 — безопасное восстановление (Recovery Failsafe)

**Статус:** документация согласована с реализацией в `StartupRecoveryService`, `SettingsService` и leases/recovery journal.  
**Полная runtime-приёмка** требует Windows 10/11.

## Цель

Обеспечить, чтобы сбой запуска, аварийное завершение или повреждение данных пользователя не оставляли Aether в неработоспособном состоянии и не ломали приоритеты чужих процессов.

## Реализованные механизмы

### 1. StartupRecoveryService
- Анализирует предыдущий запуск (флаги, journal, backup).
- Автоматически включает **Safe Mode**, если предыдущий запуск был прерван.
- Позволяет принудительно запросить:
  - `Aether.exe --safe-mode`
  - `Aether.exe --normal-mode` (однократный обычный запуск после анализа)

### 2. Recovery journal / priority leases
- Любое изменение приоритета процесса (game boost / governor) записывается с:
  - PID
  - Creation time
  - Полный канонический путь EXE
  - Windows Session ID
  - Исходный класс приоритета
- При закрытии игры, выходе Aether или аварийном завершении lease используется для **восстановления** исходного приоритета.
- Процессы **не** приостанавливаются и **не** завершаются.

### 3. Backup настроек
- Перед критическими операциями создаётся backup в `%LOCALAPPDATA%\Aether`.
- При повреждении основного JSON настроек система пытается восстановиться из последнего backup.

### 4. Handle-guarded I/O
- Чтение манифестов магазинов, plugin.json и ряда конфигурационных файлов идёт через bounded handle-relative streams.
- Это снижает риск path traversal и чтения вне ожидаемых каталогов.

## Что проверять на Windows (acceptance)

1. Прервать запуск Aether (Task Manager) → следующий запуск должен предложить/включить Safe Mode.
2. Включить governor, запустить игру, убить Aether → приоритет фоновых EXE должен вернуться.
3. Повредить `settings.json` → приложение должно подняться из backup или с defaults.
4. `--safe-mode` и `--normal-mode` работают как ожидается.
5. Discord и системные процессы никогда не получают `BelowNormal`.

## Связанные документы
- [Восстановление данных](11_DATA_RECOVERY.md)
- [Диагностика и troubleshooting](55_TROUBLESHOOTING_RU.md)
- [Performance boost](53_PERFORMANCE_BOOST_RU.md)
- [Архитектура](02_ARCHITECTURE.md)

## Ограничения
- Полный failsafe (disk full, ACL denial, concurrent write) проверяется только на реальной Windows-машине.
- Статическая валидация и Linux-среда не заменяют runtime acceptance.
