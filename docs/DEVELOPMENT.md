# Разработка Aether

## Требования
- Windows 10/11 x64
- .NET 8 SDK
- (опционально) Python 3.10+ для статических валидаторов

## Быстрый старт
```powershell
dotnet restore .\Aether.sln
dotnet build .\Aether.sln -c Release --no-restore
dotnet run --project .\src\Aether\Aether.csproj -c Release --no-build
```

Или запустите `Start-Aether.vbs` из корня — скрытый launcher соберёт и откроет приложение без командного окна.

## Статическая проверка (можно и на Linux)
```powershell
python .\tests\Validate-Aether-Static.py
```
Текущий gate проверяет:
- Документацию
- Stage 3.18.12 (инфраструктура)
- Stage 3.25 (последний этап)

## Плагины
Пример находится в `docs/examples/AetherPluginSample/`.

1. Соберите sample:
   ```
   dotnet build docs\examples\AetherPluginSample\Aether.Plugin.Sample.csproj -c Release
   ```
2. Создайте папку `%LOCALAPPDATA%\Aether\Plugins\sample.hello\`
3. Скопируйте туда `Aether.Plugin.Sample.dll` и `plugin.json`
4. Включите плагин в менеджере Aether и перезапустите приложение.

## Важные правила
- Не останавливать/завершать чужие процессы.
- Любое изменение приоритета должно быть обратимым (lease + recovery journal).
- Не обещать прирост FPS — только системная телеметрия.
- Темы — data-only (palette.json). Исполняемый код из темы не загружается.
- Новые изменения — маленькими этапами + обновление соответствующего Stage-документа и валидатора.

## Документация
См. [индекс](00_README.md), [руководство разработчика](52_DEVELOPER_GUIDE_RU.md) и [roadmap](06_ROADMAP.md).
