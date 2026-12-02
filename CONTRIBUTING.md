# Участие в разработке Aether

Перед изменениями прочитайте [архитектуру](docs/02_ARCHITECTURE.md), [руководство разработчика](docs/52_DEVELOPER_GUIDE_RU.md) и [release checklist](docs/56_RELEASE_CHECKLIST_RU.md).

## Подготовка

Нужны Windows 10 (19041+) / Windows 11 x64, .NET 8 SDK, Python 3.10+ и PowerShell 5.1+.

```powershell
python -m pip install pygments pyyaml lxml
dotnet restore .\Aether.sln
python .\tests\Validate-Aether-Static.py
```

## Правила изменений

1. Сохраняйте границы сервисов и не блокируйте WPF Dispatcher длительными операциями.
2. Любая работа с процессами должна проверять PID, creation time, путь и Windows session; PID не является достаточной идентичностью.
3. Изменения системных параметров должны быть opt-in, обратимыми и покрытыми rollback-тестами.
4. Не добавляйте `shell=True`, `eval`, `os.system`, скрытое повышение прав или массовое завершение процессов.
5. Темы остаются data-only: не загружайте пользовательские XAML, DLL или скрипты.
6. Не обещайте FPS gains, DRM-совместимость или sandbox для плагинов без соответствующей реализации и тестов.
7. Обновляйте русскую документацию и проверки вместе с кодом.

Используйте PR template. Укажите scope, выполненные проверки и всё, что не удалось проверить.
