# Aether 0.9.0 — Stage 3.18.2: EpicScanner handle-based integration

## Цель и границы

Stage 3.18.1 добавил независимое Windows-модуль `WindowsHandleFileGuard`, но не подключал его к сканерам. Этот инкремент подключает его к двум критичным точкам `EpicScanner`: чтение каждого `.item` и подтверждение `LaunchExecutable` внутри исходного `InstallLocation`.

Интеграция намеренно ограничена Epic. Steam, VK Play, Battle.net, Ubisoft Connect, EA app и Rockstar в этом этапе не менялись.

## Изменения в EpicScanner

### Чтение manifest

`ScanManifestsDirectory` теперь сохраняет `requestedManifestsDirectory` до `Path.GetFullPath`. Нормализованный путь остаётся нужен для перечисления, но handle guard получает оригинальное написание root. Это важно: если до проверки вызвать `Path.GetFullPath`, строковые `..` компоненты исчезнут, и API уже не сможет их отклонить как исходный ввод.

Для каждого результата `Directory.EnumerateFiles` сканер передаёт только `Path.GetFileName(manifest)` вместе с первоначальным root в `TryOpenReadFileWithinDirectory`. JSON парсится из возвращённого guarded stream. Сканер не использует `FileStream(manifest, ...)` и не делает path-based fallback при ошибке handle guard. Лимит `MaxManifestBytes` применяется в guard к фактически открытому объекту.

Само перечисление имён остаётся path-based, однако оно не считается разрешением читать содержимое: каждый leaf name заново разрешается относительно оригинального root через handle-relative traversal. Если root или любой его предок является reparse point, открытие манифеста завершается отказом.

### Проверка executable

После существующей лексической проверки и `ScannerPathSafety.IsSafeFileWithinDirectory` сканер дополнительно вызывает `TryOpenFileHandleWithinDirectory` с исходным `installLocation` и относительным `launchExecutable`. Атрибутный lease удерживает конечный файл и цепочку родительских каталогов, пока кандидат проходит проверки identity/dedup и добавляется в результат.

Это не является гарантией для будущего запуска процесса. После завершения сканирования lease закрывается, а библиотека по-прежнему хранит путь и Epic launch URI. Если между сканированием и `Process.Start` файл будет подменён, отдельная проверка перед запуском всё ещё необходима.

## File identity

При переходе с атрибутного handle на read-data handle guard теперь сравнивает `FILE_ID_INFO`, полученный через `GetFileInformationByHandleEx(..., FileIdInfo, ...)`: 64-bit serial тома и все 128 бит file ID. Старые `nFileIndexHigh/Low` дают только 64-bit идентификатор; документация Microsoft отмечает, что на ReFS 64-bit ID не гарантированно уникален. Поэтому сравнение полного `FILE_ID_INFO` точнее соответствует задаче доказать, что оба handle указывают на один объект. <https://learn.microsoft.com/windows/win32/api/winbase/ns-winbase-file_id_info> <https://learn.microsoft.com/windows/win32/api/fileapi/ns-fileapi-by_handle_file_information>

Если файловая система не поддерживает `FileIdInfo`, guard закрывается с отказом. Небезопасного fallback на 64-bit индекс или строковый путь нет.

## Regression coverage

Добавлен `TestEpicScannerRejectsReparsePointRootAncestors`:

- manifest root расположен под symlink/junction-предком, при этом конечный каталог сам по себе обычный;
- install root расположен под symlink/junction-предком, при этом сам install directory обычный;
- фикстура отдельно подтверждает, что обычная Stage 3.17 path-проверка видит обычный конечный каталог/файл, а EpicScanner затем отклоняет весь путь через handle traversal;
- отсутствие прав на создание symbolic link выводится как `[INFO]` и не маскируется под успешную проверку соответствующей ветки.

Существующие тесты Stage 3.17 остаются: JSON depth/BOM/duplicate properties, ambiguous catalog identity, traversal, final/intermediate reparse point.

## Проверки и ограничения

В текущей среде выполнены только статическая проверка исходников/структуры и проверка применения diff к собранному Stage 3.17 candidate tree. .NET SDK/MSBuild и Windows отсутствуют, поэтому не заявляются compilation, исполнение C# regression tests, NTFS/SMB runtime-проверка или WPF smoke test.

Обязательная приёмка на Windows 10/11 с .NET 8 SDK:

```powershell
.\tests\Invoke-AetherDoctor.ps1 -Build -RunRegressionTests
.\tests\Run-Aether-RegressionTests.ps1 -Configuration Release
```

Дополнительно выполнить из корня репозитория:

```powershell
dotnet run --project .\tests\Aether.HandleGuard.Tests\Aether.HandleGuard.Tests.csproj -c Release
```

Успех этих проверок — условие перед Stage 3.18.3, где будут подключены остальные store scanners.
