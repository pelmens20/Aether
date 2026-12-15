# Changelog

## 1.0.2-fix1 — 2026-12-15

### Исправления
- Исправлен сбой `dotnet publish` (exit code 1): в `VideoPlayerStateService.cs` добавлен `using System.IO;`.
- `Start-Aether.ps1`: restore перед publish, понятные ошибки и хвост `launcher.log` в MessageBox.
- `app.manifest`: версия сборки выровнена с 1.0.2.
- `Aether.csproj`: явный `CopyToPublishDirectory` для Assets/Themes.

### Документация
- Добавлен `BUILD.md` с инструкциями по сборке и типичным ошибкам publish.


## Stage 3.28 — окно, системные контролы и Video Command

- Убрано автоматическое сворачивание главного окна при запуске игры; миграция старого `MinimizeOnGameLaunch` отключает прежнее поведение.
- Удалено выделение/подключение консоли из GUI-приложения. Удалён `start.bat`; штатный скрытый запуск — `Start-Aether.vbs` или ярлык установленного `Aether.exe`.
- Сегментные кнопки, выпадающие списки и ползунки получили общие тёмные WPF-шаблоны с тематическими цветами, состояниями hover/drag и контрастным бегунком.
- Добавлен сохраняемый регулятор яркости рабочей области Aether.
- Video Command переработан, открывается развёрнутым, поддерживает отдельный полноэкранный режим, тематические контролы, яркость/громкость HTML5-видео, историю поиска/переходов, очередь и восстановление последней страницы.
- Добавлены ограниченное по размеру и проверяемое HTTP/HTTPS-хранилище состояния видеоплеера, документация Stage 3.28 и статический валидатор.
- Полная Windows WPF-сборка и ручная проверка не выполнялись в Linux-среде; их выполняет Windows CI и локальная приёмка.

## Stage 3.27 — GitHub-ready и визуальная полировка

- Переработан корневой README: возможности, три темы, требования, установка, проверки, ограничения и навигация по документации.
- Добавлен SVG-баннер GitHub README и отдельное руководство по визуальной системе.
- Добавлены per-user Install/Uninstall PowerShell scripts: установка из готового релизного архива или сборка из исходников, ярлыки, обновление и сохранение пользовательских данных по умолчанию.
- Добавлен GitHub Release workflow: Windows x64 self-contained publish, проверки, ZIP-артефакт и создание Release по тегу `v*`.
- Добавлены шаблоны issue/PR, CONTRIBUTING.md и SECURITY.md.
- Усилен фон трёх тем динамическими радиальными акцентами; декор не перехватывает ввод.
- Статический gate включает проверки визуальной идентичности и установщика. Историческая checksum-цепочка Stage 3.18.12 явно пропускается, если её манифест отсутствует в переданном снимке исходников.

## 1.0.2 / Stage 3.26

- Надёжность старта, восстановление после прерванного запуска и диагностика. См. `docs/64_STAGE3_26_STARTUP_RELIABILITY_RU.md`.

# Changelog — Aether

## 1.0.2 · Technical ideal pass (2 декабря 2026)

- Static gate PASS; startup/recovery/console/boot.log; shell chrome + hotkeys
- Health quick vs full; game performance summary + adaptive governor refresh
- Scanners regression API surface complete
- Docs: readiness, game optimization, technical ideal status

## 1.0.2 · Stage 3.26 (1 декабря 2026)

### Добавлено
- Надёжный старт: `--console`, boot.log, MessageBox при fatal, recovery «Обычный режим» и сброс Safe Mode marker.
- Горячие клавиши: F5 сканирование, Esc выход, F1 диагностика.
- Health check и расширенный diagnostic report (без путей игр).

### Исправлено
- Тихий выход WinExe без видимой ошибки.
- Recovery window после сбоя конструктора ShellWindow.

## 1.0.2 · Stage 3.25 (1 декабря 2026)

### Добавлено
- Baseline-relative дельты в CSV-отчётах игровых сессий (`cpu_delta_pp`, `ram_used_delta_mb`, `gpu_3d_delta_pp`, `vram_dedicated_delta_mb`).
- Документация Stage 3.25 и обновлённые user/developer guides.

### Исправлено / стабилизировано (финальная полировка)
- Восстановлен отсутствующий документ Recovery Failsafe.
- Исправлены битые ссылки в индексе документации.
- Добавлен `.gitignore`.
- Убраны пустые дублирующие корневые каталоги.
- Cumulative static validation приведена к актуальному состоянию (Documentation + Stage 3.18.12 + Stage 3.25).
- Обновлён `start.bat` для удобного запуска с корня репозитория.

### Известные ограничения
- Полная сборка и runtime acceptance возможны только на Windows 10/11 + .NET 8 SDK.
- FPS / frametime / 1% lows внутри Aether не измеряются (только системная телеметрия CPU/RAM/GPU).
- Постоянная очередь видео и полные растровые theme packs — будущая полировка.

## Ранее (Stage 3.19 – 3.24)

- Product scope pivot: минимальная игровая оболочка.
- Per-app governor по точному EXE-пути.
- Встроенный WebView2 мини-видеоплеер.
- Три data-only темы (Warhammer / Crimson / Warface).
- CSV performance reports (Stage 3.24) + build fixes (3.24.1).
- Изолированный plugin worker (опционально), handle-guarded I/O магазинов, process lineage и т.д.

Подробности по каждому этапу — в `docs/` и `STAGE-*.txt` манифестах.
