# Полный аудит Aether — Aether-fixed (2).zip

**Дата аудита:** 30 ноября 2026 г.  
**Исходная база:** `Aether-fixed (2).zip`  
**SHA-256 исходного архива:** `b492da63b06865832966781561fea54f9de3d30b6e3f09209f0b99ce19477aee`  
**Состав архива:** 154 файлов, 1 356 256 байт распакованных данных.

## 1. Итог

Проект представляет собой Windows-only приложение на .NET 8 / WPF. В исходнике присутствуют игровые сканеры Steam, Epic, VK Play и дополнительных магазинов; библиотека игр, история сессий, process lineage, темы, интеграции, метаданные, плагины, recovery/diagnostics и несколько слоёв тестов. По исходному архиву были доступны исходники, а не только compiled binaries.

В исходном дереве были найдены блокирующие проблемы вокруг plugin management и тестовой инфраструктуры. Stage 3.18.12 исправляет наиболее важные из них: добавляет отсутствующий regression project, включает тестовые проекты в solution, исправляет путь к CI validation, восстанавливает исполняемую цепочку static validators и ужесточает каталог/загрузку плагинов.

**Не утверждается:** что проект собран или C# тесты исполнены на Windows. В среде анализа не установлены `dotnet`, `csc`, `msbuild` и `pwsh`. Лексическая/static-проверка не является заменой компиляции и runtime acceptance.

## 2. Архитектурное состояние

- **UI:** WPF/XAML, основной shell содержит значительный объём code-behind и остаётся кандидатом для постепенного выделения ViewModel/команд. Большой рефакторинг UI намеренно не совмещён с исправлением тестовой инфраструктуры.
- **Application services:** настройки, журналы, recovery, метаданные, sound/theme/startup registration, process/session tracking и performance control.
- **Launcher:** Steam, Epic, VK Play и дополнительные store adapters; общий `GameLibraryScanner` сопоставляет/дедуплицирует найденные сущности.
- **Security:** `WindowsHandleFileGuard` обеспечивает bounded handle-relative open/enumeration для ряда источников; `AdditionalStoreHandleGuard` содержит ограниченные Battle.net/EA/PE helpers; `ProcessLaunchService` удерживает validation lease на период вызова запуска, но ShellExecute/URI и последующий process identity не равны гарантии запуска того же физического file object.
- **Plugins:** плагины загружаются в процессе Aether и имеют права текущего пользователя; `AssemblyLoadContext` не является sandbox.
- **Tests/CI:** после Stage 3.18.12 `Aether.sln` содержит приложение, regression, handle-guard и scanner integration проекты. Root workflows расположены в `.github/workflows`.

## 3. Проблемы исходного архива и исправления Stage 3.18.12

### P1 — CI и test graph не соответствовали заявленному запуску

**До исправления:** `Aether.sln` включал только WPF приложение; regression runner ссылался на отсутствующий `tests/Aether.RegressionTests/Aether.RegressionTests.csproj`; regression source вызывал `PluginManager.GetCatalog()`, которого не было в менеджере; test workflow пытался запускать `--no-build` без гарантии, что проекты тестов входят в сборку solution. Кроме того, root static validator ссылался на устаревшие имена методов scanner API и завершался исключением `ValueError` вместо контролируемого набора проверок.

**Исправлено:** добавлен .NET 8 Windows regression project с ссылкой на приложение; все три тестовых проекта включены в `Aether.sln`; runner/CI сначала восстанавливают и собирают solution, затем запускают подготовленные harness; основной static validator стал orchestrator-ом соответствующих текущему дереву focused validators. Старый скрипт сохранён как `Validate-Aether-Static-Legacy.py`, чтобы не терять исторический материал.

### P1 — ID плагина использовался как часть пути без полного строгого allow-list

**До исправления:** `SetEnabled` нормализовал ID через `Trim`, затем формировал `Path.Combine(PluginDirectory, pluginId)`/manifest path без строгой проверки отдельного path component. Это создавало traversal/absolute-path риск для вызовов UI/API и затрудняло корректное отображение ошибочных manifest entries.

**Исправлено:** ограничение ID до 64 ASCII символов из allow-list, запрет `..`, rooted/ADS/path separators; ID проверяется до любых операций с путями. Невалидные папки/манифесты остаются видимыми в каталоге со статусом отказа и `CanToggle=false`.

### P1 — plugin catalog API и тестовые ожидания расходились

**До исправления:** regression cases использовали отсутствующий `GetCatalog()`. Путь данных плагинов не учитывал `AETHER_TEST_DATA_DIRECTORY`, хотя runner задавал изолированный каталог.

**Исправлено:** добавлен `GetCatalog()` для валидных и отклонённых кандидатов; plugin root/data root учитывают явный test mode. Добавлены тесты проверки, что каталог находится внутри временного test data и traversal ID не меняет sentinel-файл за пределами каталога.

### P1 — блокировка UI и timeout плагина не ограничивали синхронную часть async-метода

**До исправления:** `InitializeAsync()`/`ShutdownAsync()` могли блокироваться синхронно до возврата `Task`; обычный `WaitAsync` после вызова не ограничивает такой блокирующий пролог. Кроме того, синхронный `PluginManager.Initialize()` ожидал ограниченные worker tasks на WPF UI thread до 30 секунд и мог задержать first paint.

**Исправлено:** инициализация плагинов переведена на общий `InitializeAsync`; главное окно показывается до discovery и plugin lifecycle, повторные UI-вызовы присоединяются к одной задаче. Каталог открывается в worker task; конструктор, getter `Id` и вызов `InitializeAsync` выполняются на worker tasks. Добавлены лимиты 10 секунд на lifecycle одного плагина (конструктор/инициализация) и 30 секунд на весь startup plugin phase, общий shutdown budget — 8 секунд. Shutdown отменяет plugin initialization; plugin, который завершился после начала shutdown, не регистрируется как активный. При timeout/cancellation код плагина нельзя безопасно прервать forcibly: его task и collectible load context сохраняются до реального завершения.

### P2 — managed dependency resolver загружал DLL напрямую по пути

**До исправления:** callback `AssemblyDependencyResolver` вызывал `LoadFromAssemblyPath` по полученному абсолютному пути без повторного handle-based ограничения каталога.

**Исправлено:** resolved dependency переводится обратно в относительный путь к plugin folder; rooted, traversal и выход за каталог отклоняются; DLL открывается через handle guard, размер ограничен 128 MiB, lease удерживается на время загрузки. Возврат `null` разрешён для обычного framework/default binding; resolved plugin-private path fail-closed.

### P2 — исторические focused validators неправильно трактовали cumulative source tree

**До исправления:** Stage 3.18.7/3.18.8 manifest check продолжал сравнивать файлы с историческими hash, даже если они были изменены более поздними cumulative этапами. Один validator также ссылался на строки старой монолитной проверки вместо актуального orchestrator.

**Исправлено:** manifest gates учитывают later-stage manifests и отдельный Stage 3.18.12 manifest; numbered manifest exclusions больше не скрывают общий `STAGE-MANIFEST.txt`; Stage 3.18.2 check проверяет подключение focused validator в текущий orchestrator.

## 4. Оставшиеся зоны риска (не объявлены исправленными)

1. **Процессный launch identity.** Держать file lease до `Process.Start` полезно против части rename/write гонок, но ShellExecute/URI и поведение Windows loader/UAC не дают здесь общего доказательства, что стартовал тот же file object. Нужен отдельный Windows-native design и acceptance, особенно для elevation и launcher protocols.
2. **Authenticode / publisher policy.** Проверка подписи/издателя не внедрена. PE-структурная валидность сама по себе не подтверждает доверие к издателю.
3. **Plugin isolation.** Managed plugins исполняют произвольный код в процессе Aether с токеном пользователя. Никаких гарантий sandbox, capability model, permission prompt или publisher trust пока нет. Plugin-private native libraries не объявлены поддерживаемым безопасным контрактом.
4. **Path-based helper use elsewhere.** В исходниках остаются `File.Exists`, `Directory.Exists`, `Directory.Enumerate*`, `File.ReadAllText` и `Process.Start` в разных подсистемах. Примеры: `LibraryMetadataService`, `SteamInstallLocator`, `ShortcutScanner`, части `AppLauncher`/music integration, settings/log/recovery и UI. Они не все равнозначны уязвимости: локальные cache/settings, ресурсные файлы и системные пути имеют разные trust boundary. Их следует переводить на guarded I/O выборочно по threat model, не заменяя все файловые операции на Win32 без необходимости.
5. **Scanner inventory.** Для Steam/Epic/VK Play и дополнительных магазинов ещё нужны реальные anonymized fixtures на Windows, реальный acceptance с несколькими библиотеками и нестандартными install roots. Некоторые перечислители и launch protocols остаются path/URI-based по документации соответствующих Stage.
6. **Large UI code-behind.** Shell и некоторые окна содержат прикладную логику; постепенный MVVM extraction улучшит тестируемость, но это отдельный, рискованный функциональный refactor.
7. **Plugin manifest update.** Атомарная замена через temp + move предотвращает частично записанный JSON при обычном сбое, но не предоставляет полного native handle-relative replace contract против локального конкурентного субъекта с тем же user token.
8. **Versioning and integrity.** Контракт plugin API пока не требует `apiVersion`; в следующих этапах следует добавить совместимость API, подпись package/manifest и явно определённую policy миграции.

## 5. Проверки в текущей authoring-среде

Статические проверки проверяют текстовые инварианты, XML csproj, workflow YAML, лексическую структуру C# и состав/хэши пакетов. Они **не компилируют C#**.

Выполнены/доступны в Stage 3.18.12:
- focused Stage 3.18.1–3.18.9 validators;
- Stage 3.18.10 additional-store integration validator;
- Stage 3.18.11 guarded launch validator;
- Stage 3.18.12 build graph/plugin hardening validator;
- technical source validator;
- current cumulative `tests/Validate-Aether-Static.py` orchestrator.

Не выполнены локально: `dotnet restore`, `dotnet build`, C# harness execution, WPF startup/smoke test, NTFS/reparse/rename native acceptance, реальный запуск игр/магазинов. Это должен подтвердить Windows CI и ручная приемка на Windows 10/11.

## 6. Приоритетный план дальнейшего развития

1. Получить зелёные Windows CI результаты: restore/build всего solution, portable handle tests, full regression suite, scanner integration suite.
2. Исполнить real-store acceptance для Steam/Epic/VK Play/Battle.net/EA/Ubisoft/Rockstar и сохранить anonymized fixtures.
3. Уточнить launch threat model: ShellExecute/UAC, protocol URI, launcher child process, identity correlation; не обещать handle-bound launch там, где API этого не даёт.
4. Добавить Authenticode publisher policy для native executables и plugin packages (с configurable allowlist, revocation/network policy и fail behavior).
5. Укрепить path-based I/O по threat model: shortcuts, install roots, metadata/cache images, export/import, settings and diagnostics.
6. Версионировать plugin API, определить update/signing/package lifecycle; при необходимости вынести сторонние плагины в отдельный process с IPC вместо in-process sandbox claim.
7. Поэтапно выделять ShellWindow code-behind в ViewModels/services и покрывать новые команды UI tests.
8. Добавить performance baselines для scanning/cancellation/memory и регрессионные datasets больших библиотек.

## 7. Что содержит Stage 3.18.12

- Исправления `PluginManager` и `PluginManagerWindow`.
- Отсутствующий regression `.csproj` и ссылку `InternalsVisibleTo` для тестовой сборки.
- Обновление `Aether.sln` с тестовыми проектами.
- Обновление Windows CI, runners, Doctor и validators.
- Root `.gitignore`, актуальную документацию plugin security, full audit и roadmap.
- `STAGE-3.18.12-MANIFEST.txt` с SHA-256 изменённых/новых файлов.

Legacy nested workflow оставлен в дереве как явно помеченный исторический fixture: GitHub Actions не обнаруживает workflows внутри `src/Aether/.github/workflows`; активные workflows находятся в корневом `.github/workflows`. ZIP сохраняет fixture для истории, а root workflows являются единственной исполняемой конфигурацией CI.

## Follow-up Stage 3.18.13 — асинхронный интерфейс каталога плагинов

После Stage 3.18.12 дополнительная проверка показала, что startup discovery уже выполнялся в worker task, но окно менеджера продолжало синхронно вызывать `GetCatalog()` и `SetEnabled()` из WPF event handlers. Это могло блокировать dispatcher при enumerating каталога, чтении манифестов и атомарной записи состояния плагина.

Stage 3.18.13 добавляет `GetCatalogAsync` и `SetEnabledAsync`, передаёт `CancellationToken` в handle-based directory enumeration, отменяет устаревшие запросы обновления каталога и отбрасывает запоздалые результаты. Окно отменяет незавершённые операции при закрытии. Синхронные API оставлены для совместимости, но текущий UI менеджера ими не пользуется.

Остающееся ограничение: чтение отдельного `plugin.json` синхронное, однако размер файла ограничен 32 KiB, а cancellation проверяется до открытия и после чтения. Фактическая WPF отзывчивость и .NET 8 runtime acceptance требуют выполнения Windows CI и ручного UI smoke test.
