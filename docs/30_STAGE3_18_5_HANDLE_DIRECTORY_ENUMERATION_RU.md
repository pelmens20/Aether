# Stage 3.18.5 — Handle-based directory enumeration

## Цель

Убрать path-based перечисление файлов и каталогов из VK Play. Предыдущие этапы защищали чтение отдельных файлов, но `Directory.EnumerateFiles` и `Directory.EnumerateDirectories` всё ещё возвращали имена через повторное разрешение строковых путей. На этом этапе перечисление выполняется с уже открытого directory handle.

## Реализация

### `WindowsHandleFileGuard`

Добавлены API:

- `TryValidateDirectoryByPath` — открывает абсолютный каталог, обходя volume/share root и каждый компонент через уже открытый parent handle. Нормализованная строка возвращается только как адрес для последующего открытия, а не как постоянная security lease.
- `TryEnumerateDirectoryByPath` — абсолютная точка входа для получения snapshot одного каталога.
- `TryEnumerateDirectoryWithinDirectory` — перечисляет каталог, заданный относительно доверенного root; пустой relative path означает сам root.

Внутри используется `NtQueryDirectoryFile` с `FileNamesInformation` и `ReturnSingleEntry=false`: один 64-КиБ native buffer позволяет получить несколько записей за вызов. Структура `FILE_NAMES_INFORMATION` проверяется до чтения имени: размер должен быть не меньше фиксированных 12 байт, `FileNameLength` — положительным, чётным и не превышать 255 UTF-16 code units, а диапазон имени — помещаться в реально возвращённый буфер. Для каждой записи также проверяются границы и 4-байтовое выравнивание `NextEntryOffset`.

Полученное имя не считается доверенным. Оно открывается относительно того же parent directory handle с `FILE_OPEN_REPARSE_POINT`. Атрибуты читаются с открытого объекта. Reparse points и device objects исключаются. Если запись исчезла, стала недоступной или изменилась во время перечисления, она пропускается и учитывается в `skippedEntryCount`; никакой path-based fallback не используется.

### Ограничения и отказоустойчивость

- API принимает лимит от 1 до 50 000 записей на каталог. VK Play запрашивает до 20 000 совокупных записей, поскольку snapshot содержит и файлы, и каталоги; прежний бюджет в 10 000 сохраняется отдельно для каждого типа при последующей обработке.
- Если реальное число записей превышает переданный лимит, API возвращает `false` и не выдаёт частичный snapshot. Это преднамеренный fail-closed режим.
- Отмена передаётся через `CancellationToken` и выбрасывает `OperationCanceledException`, а не превращается в пустой список.
- `.` и `..` пропускаются. Небезопасные имена, reparse points, device objects и записи, которые не удалось безопасно открыть, не попадают в результат.
- Каждый перечисленный файл/каталог проверяется открытием относительно directory handle. Сам snapshot не удерживает handle после возврата; перед чтением или запуском файла выполняется новое guarded open.
- Файловая система может изменяться параллельно с `NtQueryDirectoryFile`: результат — bounded snapshot, а не атомарный снимок всей библиотеки. Вновь появившиеся или исчезнувшие записи могут не попасть в результат. Это не ослабляет containment: всякая выданная запись была открыта относительно проверенного parent handle, а последующее использование повторно проверяется.

### VK Play

`VkPlayScanner` переведён на новые API в следующих местах:

- проверка корней, полученных из конфигурации, GameCenter.ini и стандартных путей;
- первичное перечисление игровых папок и ярлыков в `ScanRoot`;
- рекурсивный обход Start Menu/Desktop `.lnk` в `FindShortcuts`;
- рекурсивное перечисление кандидатных EXE/CMD/BAT в `EnumerateCandidateFiles`;
- проверка Start Menu/Desktop каталогов до их сканирования.

В `VkPlayScanner.cs` больше нет `Directory.EnumerateFiles`, `Directory.EnumerateDirectories` или `Directory.Exists`. Пути строкой формируются для карточек библиотеки и COM-интерфейса, но перед следующим открытием/перечислением проверяются заново через handle guard.

## Регрессионное покрытие

Изолированный `Aether.HandleGuard.Tests` расширен проверками:

1. абсолютное перечисление каталога;
2. перечисление подкаталога относительно root handle;
3. перечисление самого root при пустом relative path;
4. классификация файлов и каталогов и длина файла с открытого handle;
5. отказ от `..` и абсолютного обхода;
6. отказ от частичного snapshot при превышении лимита;
7. передача `OperationCanceledException`;
8. отказ от reparse-point root;
9. пропуск reparse-point дочерних каталогов и файлов без перехода по ссылке;
10. handle-based проверка абсолютного корня до возврата нормализованной строки.

Условные symlink-фитстуры остаются зависимыми от разрешения Windows на создание ссылок.

## Проверки и ограничения приёмки

Статические проверки Stage 3.18.1–3.18.5 подтверждают наличие API/контрактов, структуру C#, отсутствие path-based directory enumeration в VK Play, test seams и пакетную целостность. Они не исполняют P/Invoke.

Не выполнены в authoring-среде:

- `dotnet restore` / `dotnet build`;
- C# regression executable на Windows;
- NTFS/ReFS/SMB runtime-проверки;
- live VK Play GameCenter acceptance.

Для приёмки на Windows 10/11 с .NET 8 SDK:

```powershell
.\tests\Run-Aether-HandleGuardTests.ps1 -ProjectRoot .
.\tests\Invoke-AetherDoctor.ps1 -ProjectRoot . -Build -RunRegressionTests
```

Stage 3.18.5 не решает COM path identity для `WScript.Shell` и не удерживает executable lease от discovery до `Process.Start`. Эти задачи остаются отдельными этапами.
