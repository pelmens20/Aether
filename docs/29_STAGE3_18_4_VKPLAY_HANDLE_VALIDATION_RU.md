# Stage 3.18.4 — VK Play handle-based source and target validation

## Цель

Убрать path-based чтение/проверку важных VK Play файлов там, где сканер может открыть объект через `WindowsHandleFileGuard`. Этап ограничен `VkPlayScanner` и общей absolute attribute-only точкой входа. Рекурсивное перечисление файлов и каталогов не переводится на handles в этом этапе.

## Изменения

### `WindowsHandleFileGuard.TryOpenFileHandleByPath`

Добавлена абсолютная точка входа, возвращающая `GuardedFileHandle` для проверки обычного файла без открытия data stream. Путь должен быть полностью квалифицированным. Он разделяется на volume/share root и исходные компоненты; `.`/`..`, ADS, пустые и alias-компоненты проходят через существующий fail-closed parser. Все промежуточные каталоги открываются относительно уже открытого родителя. Lease удерживает конечный объект и ancestor directory handles; его share mode не разрешает совместные write/delete операции.

### `VkPlayScanner`

- `GameCenter.ini` читается из `TryOpenReadFileByPath` с лимитом 1 MiB, размером с handle и BOM-aware `StreamReader`. `File.ReadLines` больше не используется.
- Обнаружение `GameCenter.exe` через LocalAppData и uninstall registry принимает только `.exe`, который открывается как обычный файл через absolute handle guard.
- Перед чтением `.lnk` через COM `WScript.Shell` создаётся attribute-only lease на сам ярлык и его directory ancestors; lease удерживается до завершения COM чтения. Размер `.lnk` ограничен 1 MiB.
- `.exe`/`.cmd`/`.bat` launch targets проходят absolute handle open до принятия. Проверка version metadata выполняется при удерживаемом lease; если metadata API не может открыть файл, используется filename-only score, поскольку product name является необязательным.
- Отбор расширений выполняется до native open, чтобы не открывать произвольные файлы в поиске launch targets.

### Регрессионное покрытие

- `Aether.HandleGuard.Tests` проверяет absolute attribute-only open, отказ от traversal и relative path, запрет rename при удерживаемом lease и отказ от symlink по абсолютному пути.
- `TestVkPlayScannerFixtureDiscovery` дополнительно проверяет существование возвращённого target и сохраняет conditional reparse-point fixtures для directory/file targets.

## Проверки

Статическая валидация проверяет API-контракт, отсутствие `File.ReadLines`/`File.ReadAllText` в VK source read path, удержание shortcut lease вокруг COM, handle guard для launcher/targets/version metadata, тестовые сценарии и документацию. Python `py_compile`, XML parsing и C# lexical delimiter validation используются как source/package checks.

## Границы и безопасность

- `Directory.EnumerateFiles`/`EnumerateDirectories`, `Directory.Exists` и path-based discovery roots пока сохраняются. Перечисленные пути не считаются доверенными: перед принятием файла выполняется новое handle-based открытие, которое откажет при reparse point в любом предке абсолютного пути.
- Явно выбранный пользователем root, если он сам является junction/symlink, теперь может дать нулевой импорт: absolute guard отвергает reparse point на любом предке. Это осознанное fail-closed поведение.
- COM API `WScript.Shell` принимает путь, а не уже открытый handle. Lease удерживается во время вызова, что блокирует совместную запись/удаление/rename, но тест не может доказать, что COM потребил тот же native handle.
- Lease закрывается после discovery. Он не гарантирует, что более поздний `Process.Start` запустит тот же объект. Безопасный запуск/launch-time validation — отдельный этап.
- Реальные .NET build, regression executable, WPF и live VK Play acceptance должны быть выполнены на Windows 10/11 с .NET 8 SDK.
