# Aether 0.9.0 — Stage 3.13: безопасный разбор манифестов Steam и Epic

## Цель

Сделать обнаружение установленных игр более предсказуемым на повреждённых, старых и нестандартных локальных манифестах. Этап не утверждает, что клиент Steam/Epic или реальные игры были запущены: он закрывает файловую часть discovery и добавляет детерминированные регрессионные фикстуры.

## Реализовано

### Steam VDF

Добавлен `SteamVdfParser` — ограниченный парсер подмножества Valve KeyValues/VDF, используемого `libraryfolders.vdf` и `appmanifest_*.acf`:

- поддерживает вложенные объекты и последовательность key/value;
- игнорирует `//` комментарии вне quoted string;
- разбирает экранированные кавычки, обратные слеши, `\n`, `\r` и `\t`;
- сохраняет регистр и повторяющиеся ключи, поиск ключей не зависит от регистра;
- корректно отклоняет незакрытые объекты, лишние закрывающие скобки, ключи без значения и незавершённые quoted values;
- ограничивает документ 4 МиБ, глубину 32 уровня и 100 000 VDF entries.

`GetLibraryFolderPaths()` поддерживает оба встречающихся формата:

```text
"LibraryFolders"
{
    "0" "D:\\SteamLibrary"        // legacy string
    "1" { "path" "E:\\SteamGames" } // nested object
}
```

Сканер дополнительно ограничивает `libraryfolders.vdf` размером 4 МиБ, `appmanifest_*.acf` размером 2 МиБ, числом библиотек 128 и числом манифестов на одну библиотеку 10 000.

Для каждого appmanifest:

- `appid` должен быть числом и совпадать с ID в имени `appmanifest_<appid>.acf`;
- `installdir` должен быть относительным;
- нормализованный путь обязан оставаться внутри `steamapps/common`;
- каталог установки должен существовать.

Сканер по-прежнему не выбирает произвольный EXE в папке Steam-игры: запуск идёт через `steam://rungameid/<appid>`.

### Epic manifests

Добавлена детерминированная точка входа `EpicScanner.ScanManifestsDirectory()` для проверки изолированных каталогов. Обычный `Scan()` по-прежнему использует ProgramData.

- один `.item` ограничен 1 МиБ;
- один проход ограничен 4096 манифестами;
- root JSON обязан быть объектом;
- пропускаются incomplete install, DLC, `bIsApplication=false`, `bIsExecutable=false`;
- install directory должен существовать;
- `LaunchExecutable` не может быть абсолютным, должен разрешаться внутрь install directory и существовать как файл;
- повторные записи одного executable дедуплицируются.

## Новые regression scenarios

`tests/Aether.RegressionTests/Program.cs` содержит следующие сценарии:

1. `TestSteamVdfLibraryFolderFormats` — legacy и modern `libraryfolders.vdf`.
2. `TestSteamVdfEscapesAndComments` — комментарии, escaped quotes, `//` внутри строки и поиск корневого ключа.
3. `TestSteamVdfRejectsInvalidDocuments` — незакрытый объект, лишняя скобка, unterminated string, oversized document и excessive nesting.
4. `TestSteamScannerFixtureDiscovery` — несколько библиотек, duplicate path, неверное соответствие AppID, traversal и повреждённый manifest.
5. `TestSteamInstallDirectoryTraversal` — абсолютные пути, `..` и разрешённый относительный путь.
6. `TestEpicScannerFixtureDiscovery` — валидная игра, дубликат executable, incomplete install, DLC, non-application/non-executable, traversal, absolute/missing EXE, malformed/root-array/oversized JSON.

Фикстуры создаются внутри уникального временного `AETHER_TEST_DATA_DIRECTORY`; пользовательские настройки Steam/Epic и установленные игры не изменяются.

## Проверки в среде разработки

- `python tests/Validate-Aether-Static.py` — PASS.
- `python -m py_compile tests/Validate-Aether-Static.py` — PASS.
- XML/XAML/project structural checks — входят в static validator.
- PATCH application и сравнение payload выполняются отдельно при сборке пакета.

.NET SDK, PowerShell и Windows WPF runtime в среде разработки отсутствуют. Поэтому C# regression executable, `dotnet restore`, `dotnet build` и live-store acceptance не заявляются как выполненные.

## Windows acceptance

На Windows 10/11 с .NET 8 SDK выполнить из корня репозитория:

```powershell
python tests\Validate-Aether-Static.py
.\tests\Invoke-AetherDoctor.ps1 -ProjectRoot . -Build -RunRegressionTests
```

Затем провести ручную проверку:

1. В Steam должны обнаруживаться игры из основной библиотеки, legacy string library и modern object library.
2. Повреждённые или не совпадающие по AppID манифесты не должны импортироваться.
3. Папка `installdir` не должна позволять импортировать путь за пределами `steamapps/common`.
4. В Epic должна импортироваться завершённая игра с существующим EXE, а DLC/incomplete/повреждённые записи не должны появляться.
5. Повторный scan не должен создавать копии или сбрасывать пользовательские данные (избранное, время, категории, ручной порядок).
6. Отменить scan во время перечисления файлов и убедиться, что отмена корректно распространяется наверх.

После Windows build/regression results устранить фактические компиляторные или runtime ошибки. Затем выполнять live acceptance с несколькими установленными играми, bootstrapper и параллельными сессиями.
