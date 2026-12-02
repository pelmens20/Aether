# Aether 0.9.0 — Stage 3.18.1: Handle-Based Filesystem Security Foundation

## Статус пакета

Это первый инкремент Stage 3.18: самостоятельное Windows-ядро безопасного открытия файлов и изолированный regression harness. Пакет добавляет новые файлы и не изменяет существующие сканеры. Интеграция в `EpicScanner`, `SteamScanner`, VK Play, EA, Ubisoft и остальные источники должна выполняться поверх полного дерева Stage 3.17, после проверки фактических сигнатур и потоков импорта.

## Почему недостаточно `File.GetAttributes`

Stage 3.17 проверяет атрибуты root, промежуточных каталогов и файла, но путь остаётся строкой. Между проверкой компонента и следующим `FileStream`/`CreateFile` объект может быть заменён junction, symbolic link или другим reparse point. Это TOCTOU: проверен один объект, а открыт уже другой.

## Реализация

Добавлен `src/Aether/Launcher/WindowsHandleFileGuard.cs` с двумя публичными точками входа:

- `TryOpenFileHandleWithinDirectory(...)` — открывает обычный файл для проверки атрибутов и возвращает `GuardedFileHandle`, владеющий конечным handle и всеми родительскими handles;
- `TryOpenReadFileWithinDirectory(...)` — открывает ограниченный по размеру read-only поток (`Stream`), владеющий конечным handle и родительскими handles.

Алгоритм:

1. Требует Windows и абсолютный drive/UNC root. Device namespace, `.`/`..`, trailing-dot/space aliases и неоднозначные формы относительных путей отклоняются до нормализации. Длина пути ограничена 32 760 символами, число компонентов — 256, длина одного компонента — 255.
2. Разбивает install root на volume/share root и компоненты пути до него. Volume/share root открывается через `CreateFileW` с `FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS`.
3. Проверяет атрибуты открытого volume/share root через `GetFileInformationByHandle`: обычный каталог, без `FILE_ATTRIBUTE_REPARSE_POINT`.
4. Каждый компонент install root, а затем относительного пути файла открывается по одному относительно handle предыдущего каталога через `NtCreateFile` и `OBJECT_ATTRIBUTES.RootDirectory`. Для каталогов запрашивается право прохода (`FILE_TRAVERSE`) и чтения атрибутов; право перечисления содержимого не запрашивается.
5. Для каждого компонента используется `FILE_OPEN_REPARSE_POINT`. Тип объекта не принуждается флагами `FILE_DIRECTORY_FILE`/`FILE_NON_DIRECTORY_FILE`: в частности, документированный список совместимых флагов для `FILE_DIRECTORY_FILE` не включает `FILE_OPEN_REPARSE_POINT`. Тип проверяется после открытия по `GetFileInformationByHandle`.
6. Каталоги открываются только с правами `FILE_TRAVERSE | FILE_READ_ATTRIBUTES | SYNCHRONIZE`. `FILE_READ_DATA` не запрашивается у каталогов: документация `NtCreateFile` прямо запрещает запрашивать его при открытии directory object.
7. Конечный объект сначала открывается только для атрибутов. После подтверждения обычного файла, пока первый handle удерживает имя без совместного write/delete sharing, открывается второй handle с `FILE_READ_DATA`; атрибуты и полная идентичность `FILE_ID_INFO` (64-bit volume serial + 128-bit file ID) сверяются повторно. Если идентичность отличается или тип изменился, операция завершается отказом.
8. Размер конечного файла считывается с read handle через `BY_HANDLE_FILE_INFORMATION` и сравнивается с лимитом. Возвращаемый stream фиксирует эту длину и ограничивает каждый sync/async read оставшимся числом байт; увеличение файла после открытия не расширяет разрешённый объём чтения.
9. Все родительские directory handles удерживаются на протяжении всего времени жизни возвращённого handle lease/потока. Share mode не разрешает совместные write/delete opens; операция завершается отказом при конфликте доступа. Освобождение handle-цепочки идемпотентно при повторных и конкурентных вызовах Dispose.
10. При Dispose сначала закрывается конечный файл, затем промежуточные каталоги в обратном порядке.

`NtCreateFile` — низкоуровневый NT API, поэтому этот класс намеренно изолирован и не меняет поведение остальных сканеров автоматически. При любой ошибке метод возвращает `false`; вызывающий код не должен переходить к небезопасному открытию по исходному пути как к fallback.

## Пример интеграции Epic manifest

Внутри цикла по именам `.item` файл должен открываться относительно уже проверенного `manifestsDirectory`, используя только имя файла:

```csharp
if (!WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
        manifestsDirectory,
        Path.GetFileName(manifest),
        MaxManifestBytes,
        out var stream,
        out var manifestLength,
        out var failureReason))
{
    LogService.Warn($"Skipped Epic manifest {Path.GetFileName(manifest)}: {failureReason}");
    continue;
}

if (manifestLength <= 0)
{
    stream!.Dispose();
    continue;
}

using (stream)
using (var document = JsonDocument.Parse(stream!, new JsonDocumentOptions
{
    MaxDepth = 32,
    CommentHandling = JsonCommentHandling.Disallow,
    AllowTrailingCommas = false
}))
{
    // Существующая валидация JSON и импорт остаются без изменений.
}
```

Перед добавлением executable в библиотеку его относительный путь аналогично проверяется через `TryOpenFileHandleWithinDirectory(normalizedInstall, launchExecutable, out var executableLease, ...)`. Lease следует держать через `using` до окончания проверки и закрыть после неё, если приложение пока хранит только строковый launch path.

Важно: закрытие handle и последующий запуск процесса по строковому пути создают отдельное окно времени. Поэтому этот пакет гарантирует безопасное открытие/чтение в момент проверки, но не гарантирует, что будущий `Process.Start(path)` запустит тот же объект. Для полной защиты запуска нужна отдельная политика повторной проверки непосредственно перед запуском либо handle-based процессный запуск.

## Regression harness

Добавлен самостоятельный проект `tests/Aether.HandleGuard.Tests`. Он линкует production-файл напрямую, без зависимости от WPF и остального Aether. На Windows он проверяет:

- чтение обычного файла во вложенном каталоге;
- открытие attribute-only handle;
- ограничение размера на открытом handle и жёсткий предел фактически читаемых байт;
- отклонение `..`, абсолютных путей, ADS, пустых компонентов, чрезмерной длины/глубины, зарезервированных имён устройств (включая COM¹/²/³ и LPT¹/²/³) и компонентов с завершающей точкой/пробелом;
- отклонение symbolic link в промежуточном каталоге;
- отклонение symbolic link конечного файла;
- отклонение reparse-point install root и его родительского компонента;
- запрет переименования конечного файла и родительского каталога, пока guarded stream удерживает handles.

Создание symlink может быть запрещено политикой Windows. Такие отдельные проверки печатают `[SKIP]`; остальные проверки продолжаются. На не-Windows платформах проект печатает `[SKIP]` и завершается успешно, поскольку ядро намеренно Windows-only.

Команды проверки на Windows 10/11 с .NET 8 SDK:

```powershell
dotnet run --project .\tests\Aether.HandleGuard.Tests\Aether.HandleGuard.Tests.csproj -c Release
```

## Ограничения и следующий шаг

- Этот инкремент ещё не подключён к существующим сканерам и не должен считаться завершённым Stage 3.18.
- `CreateFileW` открывает volume root или UNC share root. Все компоненты install root и все компоненты файла проходят через handle-relative `NtCreateFile`; reparse point в любом из этих компонентов отклоняется.
- Hard links не являются reparse points и не выявляются этой проверкой. Если политика Aether должна запрещать hard-link aliasing, это отдельное требование и отдельная проверка.
- Операция работает fail-closed; сетевые файловые системы/провайдеры, не поддерживающие нужные NT open semantics, могут отклонять открытие. Это безопасный отказ, а не fallback на обычный `FileStream`.
- Перед производственным включением нужно подтвердить поведение на Windows 10/11 и NTFS, затем проверить UNC/SMB отдельно.
- Нужна проверка сборкой целевого Aether проекта и фактическими регрессионными тестами; в текущей среде .NET SDK/MSBuild отсутствуют, поэтому компиляция и запуск C# harness не заявляются.

Следующий инкремент Stage 3.18.2 должен интегрировать handle-based open в Epic manifest чтение и EXE-проверку, затем по одному подключить остальные сканеры. Это требует полного исходного дерева Stage 3.17, включая solution/project-файлы и текущие версии scanner-классов.

## Ссылки на системный контракт Windows

- `NtCreateFile` — относительное открытие по `OBJECT_ATTRIBUTES.RootDirectory`; `FILE_OPEN_REPARSE_POINT` открывает сам reparse point без обычной обработки: https://learn.microsoft.com/windows/win32/api/winternl/nf-winternl-ntcreatefile
- Контракт `NtCreateFile` отдельно предписывает не указывать `FILE_READ_DATA` при открытии каталога; по этой причине конечный путь сначала проверяется handle-ом только для атрибутов, а затем read handle сверяется по file ID. Документация также определяет совместимость ShareAccess для уже открытых handles.
- `CreateFileW` — открытие directory handles и `FILE_FLAG_OPEN_REPARSE_POINT`: https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-createfilew
- `GetFileInformationByHandle` — атрибуты открытого файла: https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-getfileinformationbyhandle
- `GetFileInformationByHandleEx` / `FILE_ID_INFO` — 64-bit volume serial и 128-bit file ID для сравнения двух открытых handles: https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-getfileinformationbyhandleex и https://learn.microsoft.com/windows/win32/api/winbase/ns-winbase-file_id_info
