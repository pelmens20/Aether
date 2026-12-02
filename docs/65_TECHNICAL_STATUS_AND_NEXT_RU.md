# Технический статус Aether и что критично для лучшей работы

**База:** Stage 3.28 · **Сборка:** 1.0.2 · **Платформа:** Windows 10/11 x64 · .NET 8 / WPF

## 1. Что уже доведено технически (в исходниках)

| Область | Состояние |
|---|---|
| Библиотека игр + сканеры Steam/Epic/VK/Battle.net/Ubisoft/EA/Rockstar | Реализовано, handle-guarded I/O |
| Темы data-only (Warhammer / Crimson / Warface) | Реализовано |
| GSMTC-пульт Яндекс Музыки | Реализовано |
| WebView2 мини-видеоплеер | Реализовано в коде |
| Per-app governor + recovery journal | Реализовано |
| CSV performance reports + baseline deltas | Реализовано |
| Plugin contract + optional isolated worker | Реализовано |
| Safe Mode / `--normal-mode` / boot.log / GUI without console host | Реализовано; `--console` и AllocConsole удалены в Stage 3.28 |
| Recovery UI (обычный и safe, сброс маркера) | Реализовано |
| Hotkeys F5 / Esc / F1, quick health на старте | Реализовано |
| Regression API surface (ScanSources, FromEntries, BattleNet parser) | Реализовано |
| Static validation gate | PASS в authoring-среде |

**Важно:** static PASS ≠ Windows runtime acceptance. Без проверки на реальной машине нельзя считать продукт «идеально работающим».

## 2. Очень нужно сделать для лучшей работы (приоритет)

### P0 — без этого продукт ненадёжен

1. **Собрать и запустить на чистой Windows 10/11**
   - `Start-Aether.vbs` или ярлык установленного `Aether.exe`
   - Убедиться, что всегда появляется либо Shell, либо Recovery window без окна cmd/PowerShell
   - Проверить `%LOCALAPPDATA%\Aether\boot.log` и `%LOCALAPPDATA%\Aether\logs\launcher.log` при сбое

2. **Установить WebView2 Runtime**
   - Без Evergreen WebView2 видеоплеер не откроется
   - https://developer.microsoft.com/microsoft-edge/webview2/

3. **Прогнать regression на Windows**
   ```powershell
   dotnet build .\Aether.sln -c Release
   .\tests\Run-Aether-RegressionTests.ps1 -ProjectRoot . -Configuration Release
   ```
   - Исправить любые оставшиеся runtime assert’ы (не только compile)

4. **Governor / boost на живых процессах**
   - Discord = Keep, выбранный EXE = BelowNormal только во время подтверждённой игры
   - Восстановление приоритета при закрытии игры, выходе Aether, kill процесса
   - PID reuse, несколько игр, отказ доступа (Access Denied)

### P1 — сильно влияет на UX

5. **Реальные магазины**
   - Steam / Epic / VK Play / Battle.net: ручное сканирование, дедуп, запуск URI и EXE
   - Неверные пути, отсутствующие установки, права UAC

6. **GSMTC**
   - Управление уже запущенной Яндекс Музыкой (не admin-процессом Aether)
   - Обложка / play-pause / next-prev

7. **Темы на разных DPI / масштабах Windows (125%/150%)**
   - Полноэкранный shell, карточки библиотеки, читаемость

8. **Видеоплеер**
   - 2–3 реальных HTTPS URL (с/без DRM)
   - Always-on-top, очередь, закрытие без утечки процессов WebView2

### P2 — качество и сопровождение

9. **Не обещать FPS** — только CPU/RAM/GPU telemetry; внешний PresentMon/CapFrameX для FPS
10. **Рефакторинг `ShellWindow.xaml.cs` (~1500+ строк)** в ViewModel/сервисы — иначе любой UI-фикс рискован
11. **CI на Windows runner** — restore/build + focused tests на каждый PR
12. **Подпись бинарника (Authenticode)** перед раздачей друзьям/релизом
13. **Инсталлятор** (или zip + инструкция): .NET 8 Desktop Runtime, WebView2, ярлык

## 3. Чего делать не нужно

- Не превращать Aether в «убийцу процессов» и не стопать Discord/античит
- Не грузить исполняемый код из theme packs
- Не включать массовый BelowNormal для неизвестных EXE
- Не считать static validators заменой FPS/runtime тестам

## 4. Минимальный чеклист «можно пользоваться каждый день»

- [ ] Старт за < 3 с до видимого окна
- [ ] Библиотека видна, поиск работает
- [ ] Сканирование Steam (или ручное добавление) работает
- [ ] Игра запускается
- [ ] Музыкальный пульт реагирует на Яндекс Музыку
- [ ] После игры приоритеты фона восстановлены
- [ ] После kill Aether следующий старт с `--normal-mode` не «молчит»
- [ ] F1 пишет diagnostic без путей игр

## 5. Команды

```powershell
# Обычный запуск без консольного окна (двойной щелчок по VBS)
Start-Aether.vbs

# Ручная сборка для диагностики
dotnet publish .\src\Aether\Aether.csproj -c Release -r win-x64 --self-contained true

# Логи
%LOCALAPPDATA%\Aether\boot.log
%LOCALAPPDATA%\Aether\logs\
%LOCALAPPDATA%\Aether\healthcheck-quick.txt
%LOCALAPPDATA%\Aether\diagnostic-latest.txt
```
