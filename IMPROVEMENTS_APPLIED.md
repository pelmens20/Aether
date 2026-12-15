# Улучшения, применённые в этой поставке

1. **Критический fix publish** — `using System.IO` в `VideoPlayerStateService.cs`.
2. **Надёжный launcher** — `Start-Aether.ps1` с restore, диагностикой и читаемыми ошибками.
3. **csproj** — корректная публикация Assets/Themes, безопасные publish-свойства.
4. **manifest** — версия 1.0.2.0 вместо устаревшей 0.9.0.0.
5. **BUILD.md** — краткая инструкция «как собрать и что делать при ошибке».
6. **Очистка** — убраны пустые корневые заглушки Assets/Themes/Integrations (реальные файлы в `src/Aether`).

Рекомендуемые следующие шаги на Windows (не входят в этот пакет как runtime-проверка):
- `dotnet publish` на чистой машине
- приёмка Steam/Epic сканирования
- WebView2 Runtime
- DPI 125%/150%
- рефакторинг `ShellWindow.xaml.cs` (MVVM) — отдельный этап
