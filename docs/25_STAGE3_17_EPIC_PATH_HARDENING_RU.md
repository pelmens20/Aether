# Aether 0.9.0 — Stage 3.17: Epic Manifest Path Hardening

## Цель

Устранить расхождение между лексической проверкой пути Epic `LaunchExecutable` и реальным файловым деревом Windows. Ранее `Binaries\Game.exe` мог выглядеть как дочерний путь, хотя промежуточный `Binaries` являлся junction/symlink на внешний каталог.

## Изменения

### 1. Общая проверка безопасного файла внутри каталога

`ScannerPathSafety.IsSafeFileWithinDirectory(candidate, root)` выполняет проверки в fail-closed порядке:

1. Оба пути должны быть абсолютными.
2. Кандидат должен находиться строго внутри root, а не совпадать с ним и не иметь лишь общий строковый префикс.
3. Root должен существовать и не быть reparse point.
4. Каждый сегмент относительного пути проверяется через `File.GetAttributes`.
5. Промежуточные сегменты должны быть обычными каталогами без `FileAttributes.ReparsePoint`.
6. Конечный сегмент должен быть существующим обычным файлом, не каталогом и не reparse point.

Helper используется Epic для launch executable. Он намеренно не расширяет recursive scan и не следует по junctions.

### 2. Epic manifest reader

- Каталог `.item`-манифестов должен быть существующим обычным каталогом.
- Manifest path проверяется на reparse point до открытия.
- Размер читается через открытый `FileStream`, а JSON парсится из того же handle с `FileShare.Read`.
- Максимальная глубина JSON — 32; комментарии и trailing commas запрещены.
- Дублирующиеся имена свойств на верхнем уровне отклоняются с `OrdinalIgnoreCase`. UTF-8 BOM поддерживается явно, чтобы сохранить совместимость с прежним `File.ReadAllText`.
- `InstallLocation` ограничен 4096 символами, `LaunchExecutable` — 1024 символами; абсолютный путь и `:` (включая NTFS alternate data stream syntax) не допускаются.
- EXE должен пройти компонентную проверку `IsSafeFileWithinDirectory`.

### 3. Epic identity arbitration

Стабильный `DiscoveryKey` и составной Epic URI используются только при наличии всех трёх bounded значений: `CatalogNamespace`, `CatalogItemId`, `AppName` (каждое не более 128 символов). При отсутствии полного tuple используется path identity и launch URI по install path.

Если две валидные записи с одним stable identity указывают на разные executable paths, identity признаётся неоднозначной и не импортируется. Сканер не выбирает первый манифест.

## Регрессионное покрытие

Добавлены сценарии:

- повторяющаяся Epic identity с двумя реальными каталогами установки;
- дублирующееся поле `AppName`/`appname` (case-insensitive collision);
- JSON nesting выше лимита;
- UTF-8 BOM в `.item` сохраняет прежнюю совместимость;
- executable через symlink/junction внутри install root;
- symlink `.item` рядом с обычным манифестом;
- положительный контроль обычного файла внутри обычного каталога.

Создание symlink на Windows может требовать Developer Mode или соответствующего права. В таком окружении соответствующая часть fixture пропускается с `[INFO]`; остальные проверки всё равно выполняются.

## Проверки текущего этапа

- Static validator: 416 PASS / 0 FAIL.
- XAML: 8 файлов разобраны; handlers/name scopes проверены.
- C#: 39 файлов прошли Pygments lexical/delimiter checks.
- JSON: 3 файла проверены.
- Python validator: `py_compile` PASS.
- Patch: будет применён к чистой восстановленной Stage 3.16 базе и побайтово сравнен.
- ZIP: будет проверен на целостность и точный перечень файлов.

## Не выполнено

В текущем окружении нет .NET SDK/MSBuild и Windows runtime. Поэтому не заявляются `dotnet restore`, Release compilation, выполнение C# regression tests или live Epic Launcher acceptance. Также эта защита не является атомарной против гонки замены файловой системы между проверкой атрибутов и open. Для строгого противодействия локальному злоумышленнику понадобится handle-based Win32 open с `FILE_FLAG_OPEN_REPARSE_POINT` и проверка reparse атрибутов непосредственно у открытого handle.

## Установка

Пакет накладывается поверх Aether Stage 3.16. Закройте приложение, сохраните исходный код/commit, распакуйте ZIP в корень репозитория (папка с `Aether.sln`) с сохранением путей или выполните `git apply --check` и затем `git apply` для patch. Не устанавливайте поверх исходного `Aether(1).rar` или старых Stage 3.x.

После установки на Windows выполните:

```powershell
.\tests\Invoke-AetherDoctor.ps1 -Build -RunRegressionTests
```
