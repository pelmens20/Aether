# Release checklist Aether

Перед выдачей ZIP/PATCH или тестовой сборки проверьте пункты ниже. Непроверенные Windows-пункты должны быть прямо помечены как NOT RUN.

## Source и документация

- [ ] Обновлены `README.md`, `docs/00_README.md` и нужные тематические руководства.
- [ ] Все локальные ссылки в документационном индексе существуют.
- [ ] Текущие реализации отделены от roadmap/планов.
- [ ] Новые ограничения и известные риски явно указаны.
- [ ] Нет обещаний FPS, поддержки видеосайтов или sandbox без runtime acceptance.

## Статические проверки

```powershell
python .\tests\Validate-Aether-Static.py
python -m compileall -q .\tests
```

- [ ] XML WPF/XAML/csproj корректен.
- [ ] Workflow YAML корректен.
- [ ] Manifest paths уникальны и безопасны.
- [ ] Все payload sizes/SHA-256 совпадают.
- [ ] PATCH проверен через `git apply --check` на чистой базе указанного stage.
- [ ] ZIP integrity и список файлов проверены.

## Windows build и tests

```powershell
dotnet restore .\Aether.sln
dotnet build .\Aether.sln -c Release --no-restore
.\tests\Run-Aether-RegressionTests.ps1 -ProjectRoot . -Configuration Release
```

Также запустите portable handle-guard suite и scanner integration suite по их runner-скриптам, если stage затрагивает соответствующие компоненты.

## Manual acceptance

- [ ] Обычный запуск и выход в Windows.
- [ ] Принудительный `--safe-mode` и одноразовый `--normal-mode`.
- [ ] Повторный запуск после искусственно оставленного startup marker.
- [ ] Библиотека: ручное добавление, ручное сканирование, запуск EXE/URI.
- [ ] Темы: смена без рестарта и сохранение после повторного запуска.
- [ ] GSMTC: play/pause/previous/next для доступной Yandex Music session.
- [ ] Governor: выбранный EXE, неизвестный EXE, Discord protection, точная проверка restore после игры и shutdown.
- [ ] Settings corruption recovery: только на disposable копии данных.
- [ ] Проверка CPU/RAM/GPU/VRAM на целевой конфигурации.
- [ ] FPS/1% low benchmark — только по одинаковому воспроизводимому сценарию.

## Передача пользователю

- ZIP содержит только новые/изменённые файлы и manifest.
- PATCH имеет базу, названную в отчёте.
- Отчёт включает команды, результаты, хэши и непроверенные runtime пункты.
- Не выдавать статическую валидацию за C# build или Windows runtime.


## WebView2 mini-player acceptance (Stage 3.22)

- [ ] Windows Release build restores the pinned `Microsoft.Web.WebView2` package.
- [ ] Windows machine has Evergreen WebView2 Runtime; first-use initialization succeeds without delaying main-shell startup.
- [ ] HTTP/HTTPS navigation works; file/javascript/custom schemes and external URI launches are blocked.
- [ ] Popup requests stay in the same window; permission requests and downloads are canceled.
- [ ] HTML5 video play/pause, ±10s and volume controls work on a tested supported page.
- [ ] Queue add/remove/double-click/previous/next and compact/always-on-top controls work.
- [ ] Closing the video window releases WebView2 resources; closing Aether closes the owned mini-player.
- [ ] During a game session, `msedgewebview2.exe` is not lowered by the background governor.
- [ ] Test at least one source that blocks embedding and document the expected failure; do not claim universal site support.

## Установка и GitHub Release

- [ ] PowerShell parser принимает `Install-Aether.ps1` и `Uninstall-Aether.ps1`.
- [ ] Self-contained `win-x64` publish содержит `Aether.exe` и необходимые content-файлы.
- [ ] Установка выполняется без elevation в `%LOCALAPPDATA%\Programs\Aether`.
- [ ] Обновление поверх предыдущей версии сохраняет `%LOCALAPPDATA%\Aether`.
- [ ] Uninstall без `-RemoveUserData` сохраняет настройки и библиотеку.
- [ ] Удаление пользовательских данных требует дополнительного явного подтверждения.
- [ ] ZIP содержит инструкции и оба PowerShell-скрипта.
- [ ] WebView2 Runtime requirement указан в release notes.
