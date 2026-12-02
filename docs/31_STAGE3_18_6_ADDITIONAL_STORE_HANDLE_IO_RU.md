# Stage 3.18.6 — безопасный файловый I/O дополнительных магазинов

## Цель

Подготовить единый слой защищённого файлового доступа для Battle.net, EA app, Ubisoft Connect и Rockstar, используя `WindowsHandleFileGuard` из Stage 3.18.1–3.18.5. Значения из реестра, `ProgramData` и каталогов установки считаются недоверенным вводом. Проверка строкового пути сама по себе не разрешает последующее чтение через `File.*`.

## Реализовано

### Battle.net

- `TryReadBattleNetProductDatabase` открывает `ProgramData\Battle.net\Agent\product.db` через `TryOpenReadFileByPath`.
- Лимит источника — 32 MiB; длина берётся с уже открытого handle до выделения массива.
- Чтение выполняется порциями по 64 KiB с проверкой отмены.
- Недостаточная длина потока, превышение лимита или неожиданные дополнительные данные приводят к отказу без возврата частичного массива.
- Метод возвращает байты для существующего `BattleNetProductDatabaseParser`; сам protobuf parser в этом этапе не копируется и не изменяется.

### EA app

- `TryReadEaInstallerContentIds` открывает `__Installer\installerdata.xml` относительно корневого handle каталога установки через `TryOpenReadFileWithinDirectory`.
- Лимит файла — 4 MiB.
- XML парсится потоково, без построения полного `XDocument`.
- DTD запрещён, `XmlResolver` равен `null`, заданы лимиты символов, глубины и числа узлов.
- Content ID ограничен 100 символами; допустимы только ASCII-буквы, цифры, точка, дефис и подчёркивание.
- Результат ограничен 16 уникальными ID; дубликаты сравниваются без учёта регистра.
- Вложенная разметка внутри `contentID`, DTD, malformed XML и превышение лимитов отклоняются.
- Отмена передаётся вызывающему коду как `OperationCanceledException`.

### Ubisoft Connect, EA app и Rockstar

- `TryValidateInstallDirectory` проверяет корень и все компоненты пути через открытие native handles.
- `TryOpenExecutableWithinDirectory` возвращает `GuardedExecutableLease`: конечный EXE и родительские каталоги остаются открытыми до `Dispose`; второй guarded read handle проверяет MZ, bounded `e_lfanew`, PE signature и COFF header: ненулевую machine, 1–96 sections, `IMAGE_FILE_EXECUTABLE_IMAGE`, magic PE32/PE32+ и размер optional header до 4 KiB с проверкой границ файла. Это минимальная структурная проверка, не полный PE loader и не Authenticode/издательская проверка.
- `TryEnumerateInstallDirectory` предоставляет адаптерам общий путь к защищённым snapshots дочерних файлов/каталогов.
- Проверка install root возвращает нормализованную строку только для последующего отображения/повторной проверки; одна эта строка не является долгоживущим security lease.

## Важные ограничения и границы интеграции

В текущем доступном workspace отсутствует точный `AdditionalStoreScanner.cs` из Stage 3.16. Единственный доступный отдельный файл с этим именем имеет SHA-256 `4a7e98f70f9ddd2533781bcc1c0aadde1a2fde190c00949a6b866d5c4dac950c` и относится к Stage 3.15. Stage 3.16 изменил этот адаптер: добавил protobuf-модель `ProductInstall/UserSettings/CachedProductState/BaseProductState`, fixture registry entry points и отказ от неоднозначных установок. Перезаписывать его версией Stage 3.15 означало бы потерять эти изменения.

Поэтому Stage 3.18.6 добавляет готовые production helpers и тестовый контракт, но **не подключает их автоматически к отсутствующему Stage 3.16 `AdditionalStoreScanner.cs`**. Для полной интеграции потребуется точный файл Stage 3.16; на следующем этапе вызовы helper должны быть установлены в `ScanBattleNetDatabase`, `ScanEaAppFromEntries`, `ScanUbisoftConnectFromEntries` и `ScanRockstarFromEntries` без замены их fixture contracts.

Дополнительно:

- Проверенный EXE lease защищает объект на время обнаружения и чтения метаданных, но `Process.Start(path)` позже по-прежнему повторно разрешает строковый путь. Launch-time pinning — отдельная задача.
- Registry API не поддерживает файловые handles. Значения реестра только поставляют кандидаты; каждый путь должен отдельно проходить handle-based проверку.
- Battle.net protobuf parsing здесь не дублируется. Полученные байты следует передавать существующему `BattleNetProductDatabaseParser` из Stage 3.16.
- Windows runtime, реальный Battle.net product.db, EA manifests, COM/registry sources и WPF не проверялись в Linux authoring environment.

## Тесты

Добавлены portable XML parser checks: корректные/повторные ID, неверные ID, DTD, malformed XML, nested markup, чрезмерная глубина, число узлов, размер потока, слишком много ID, слишком длинный ID, отмена и владение входным потоком. Они запускаются до Windows-only P/Invoke части harness. В этой среде исполняемый harness не запускался: .NET SDK отсутствует; проверено наличие сценариев и структура исходников.

В Windows-only harness добавлены сценарии: guarded Battle.net file read, oversized database rejection, EA relative manifest read, DTD rejection, executable MZ/PE-header validation, lease/rename denial и traversal rejection.

## Проверка и установка

- База пакета: Stage 3.18.5.
- Пакет инкрементальный; в нём нет замены `AdditionalStoreScanner.cs`.
- Перед применением закройте Aether и сохраните резервную копию.
- После распаковки выполните на Windows с .NET 8 SDK:

```powershell
.\tests\Run-Aether-HandleGuardTests.ps1 -ProjectRoot .
.\tests\Invoke-AetherDoctor.ps1 -ProjectRoot . -Build -RunRegressionTests
```

Статическая проверка и portable parser checks не заменяют Windows build и запуск regression executable.
