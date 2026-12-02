# Stage 3.18.10 — интеграция guarded I/O в дополнительные магазины

## Основание

Работа выполнена поверх переданного пользователем `Aether(2).rar`. В архиве обнаружены актуальные исходники приложения, `AdditionalStoreHandleGuard.cs` и `WindowsHandleFileGuard.cs`, а также `AdditionalStoreScanner.cs`, который до этого не использовал новые guarded helper-ы. Важное отличие от предыдущих реконструированных этапов: изменения адресованы фактической структуре архива (`Launcher/...`), а не предполагаемому пути `src/Aether/...`.

## Реализовано

### Battle.net

- `product.db` открывается через `TryReadBattleNetProductDatabase`, который читает ограниченный файл через защищённый native handle.
- Разбор вынесен в отдельный pure parser `TryParseBattleNetProductDatabase`, доступный тестовой сборке через `InternalsVisibleTo`.
- Protobuf-разбор проверяет весь вход до конца сообщения, а не возвращает частичный список после malformed tail.
- Добавлены пределы для количества product records и декодируемых строк; UTF-8 декодируется в строгом режиме.
- Product code резервируется для дедупликации только после успешной проверки install root, чтобы ранняя повреждённая запись не скрывала последующую корректную.

### EA app

- `__Installer/installerdata.xml` читается через `TryReadEaInstallerContentIds`; path-based `File.Exists`, `FileInfo` и `XmlReader.Create(path)` удалены из адаптера.
- Введён `ScanEaAppAsync`: чтение installer XML выполняется через `TryReadEaInstallerContentIdsAsync`, с передачей `CancellationToken` до исходного stream read. Реестр остаётся синхронным источником discovery-метаданных.
- Сохранён fallback по известным именам executable, но принятие кандидата теперь выполняется через `TryOpenExecutableWithinDirectory` и проверку PE.
- XML Content ID и executable fallback остаются альтернативными подтверждениями установленной игры.

### Ubisoft Connect и Rockstar

- Registry install roots проверяются `TryValidateInstallDirectory` с обходом каталогов по native handles.
- Rockstar executable candidates проверяются через guarded executable lease и PE header validation.

### Совместимость

- Старые `BattleNetScanner`, `EaAppScanner` и `UbisoftScanner` стали compatibility facades над единым guarded pipeline. Так legacy `LibraryScanService` больше не запускает параллельную path-based реализацию тех же провайдеров.
- `GameLibraryScanner.ScanAllAsync` добавлен как асинхронная точка входа; он сохраняет независимую обработку ошибок по провайдерам и вызывает async EA adapter.
- `Desktop/ShellWindow.xaml.cs` переведён на `ScanAllAsync` через thread-pool, поэтому синхронные Steam/Epic/VK Play/Battle.net/Ubisoft/Rockstar шаги не блокируют WPF UI, а EA получает отменяемый async путь.
- Синхронный `ScanAll` и старый `LibraryScanService` сохранены для совместимости; их EA маршрут всё равно использует тот же guarded sync parser.

## Тестирование

Добавлен самостоятельный .NET 8 Windows harness без внешних NuGet test frameworks:

- валидный Battle.net protobuf record;
- malformed trailing varint и запрет partial records;
- превышение лимита product records;
- некорректный UTF-8;
- пропуск `agent` продукта;
- EA `DisplayIcon`: корректная quoted/unquoted форма с числовым icon index, отклонение relative path, не-EXE и malformed suffix;
- EA XML: уникальные Content ID, DTD rejection, точная граница 4 MiB, UTF-16 physical-byte overflow и suppression partial result;
- cancellation на async EOF-boundary probe и stream ownership;
- Windows-only интеграция guarded read EA manifest / Battle.net product.db;
- Windows-only PE executable lease fixture;
- async short-read handling and source I/O exception with no partial Content ID publication.

В `Aether.csproj` добавлено исключение `tests/**/*.cs`, чтобы код тестового executable не попадал в сборку WPF-приложения. GitHub Actions workflow выполняет restore, Release build и regression harness на Windows.

## Остаточные ограничения

- `.NET SDK` отсутствует в текущей Linux-среде, поэтому C# compilation и выполнение regression harness здесь не запускались. Результат static validator не является доказательством успешной сборки.
- CI workflow запускается только при `workflow_dispatch` или изменении отслеживаемых scanner / test / project файлов; теперь path filters включают async orchestrator, WPF entry point и friend-assembly metadata.
- Registry API остаётся отдельной поверхностью чтения; файловые значения из Registry рассматриваются как недоверенные и проходят handle validation до чтения файлов.
- `GuardedExecutableLease` удерживает объект во время проверки/создания записи, но последующий `Process.Start(path)` не привязан к тому же объекту. Launch-time handle pinning / Authenticode validation остаются отдельной задачей.
- Ubisoft сохраняет launch через `uplay://` по стабильному числовому provider ID; executable для URI-only запуска не требуется, но install root должен быть handle-validated.
- Полная acceptance на реальных Battle.net / EA / Ubisoft / Rockstar установках остаётся задачей Windows runtime CI и пользовательской среды.

## Запуск проверки на Windows

```powershell
python .\tests\Validate-Aether-Stage31810.py
.\tests\Run-Aether-ScannerIntegrationTests.ps1 -Configuration Release
.\tests\Invoke-AetherDoctor.ps1 -Build -RunRegressionTests
```
