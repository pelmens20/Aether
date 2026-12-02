# Roadmap Aether

> **Актуальный приоритет после Stage 3.22:** проверить видеоплеер на Windows и реальных сайтах; затем довести три skin-пакета и выполнить end-to-end performance acceptance. Исторические планы ниже сохранены для истории и не означают, что весь старый широкий scope входит в минимальный продукт.

## Целевой продукт

Aether — персональная полноэкранная оболочка поверх Windows. Основной экран: библиотека игр, часы/дата, три темы, мини-медиа, состояние ПК, выборочный игровой boost и простой выход в Windows. Не превращать продукт в универсальный комбайн с фоновыми агентами, marketplace и автоматическим отключением сервисов.

## Stage 3.19 — Product Focus & Shell Simplification

- [x] Библиотека — центральный экран; время и дата постоянно видны.
- [x] Скрыты необязательные плагины, массовые операции, статистика/история и быстрые внешние ссылки.
- [x] Необязательные плагины не загружаются в обычном пользовательском сценарии.
- [x] Сканирование библиотеки выполняется вручную.
- [x] Компактный GSMTC-пульт Яндекс Музыки встроен в главную панель.
- [x] Отключены устаревшие широкий governor и автосворачивание оболочки.

## Stage 3.20 — Per-App Game Boost

- [x] Пользовательские правила по полному пути EXE (`BelowNormal` / `Keep`).
- [x] Неизвестные программы не меняются; Discord и системные/аудио/античит компоненты защищены.
- [x] Проверка PID + creation time + executable path + Windows Session ID.
- [x] Журнал и обратимые priority leases.
- [x] Системное сравнение CPU/RAM/GPU 3D/VRAM до и во время подтверждённой игры.
- [ ] Windows acceptance с реальными Yandex Music/Discord EXE и FPS/1% lows benchmark.

## Stage 3.21 — Documentation & Startup Recovery

- [x] Руководство пользователя, разработчика, boost, media/themes, troubleshooting и release checklist.
- [x] Единый индекс документации и актуализация README/архитектуры/launcher/integrations.
- [x] Проверка локальных ссылок и ключевых утверждений документации.
- [x] Реализован startup marker; после прерванного запуска следующий старт использует Safe Mode.
- [x] Кнопка Safe Mode в recovery window действительно создаёт `ShellWindow(safeMode: true)`.
- [x] Одноразовые аргументы `--safe-mode` и `--normal-mode`.
- [ ] Проверить Windows WPF build, автоматический Safe Mode после аварийного завершения и обычный override на целевой машине.

## Stage 3.22 — Embedded Mini Video Player

- [x] Подключён WebView2 к отдельному WPF-окну, которое открывается из панели медиа Aether.
- [x] Добавлены HTTP/HTTPS адрес, назад/вперёд/обновить и очередь URL в пределах сеанса окна.
- [x] Добавлены play/pause, seek ±10 секунд, громкость для HTML5 `<video>`, компактный режим и always-on-top.
- [x] WebView2 profile отделён в `%LOCALAPPDATA%\Aether\WebView2`; ошибка отсутствующего Runtime не должна закрывать основную оболочку.
- [x] External URI scheme, downloads и permissions отклоняются; popup HTTP/HTTPS перенаправляется в текущее окно.
- [x] `msedgewebview2.exe` защищён от правил background governor.
- [ ] Windows build/runtime acceptance, проверка популярных источников, очереди, переключения окна и CPU/GPU поведения.
- [ ] Решить, нужна ли постоянная очередь после оценки реального использования.

## Stage 3.23 — Three Skin Packs & Desktop Polish
1. Превратить Warhammer, Crimson и Warface в три согласованных набора: палитра, фон, типографика, карточки игр, мини-плеер, иконки и состояния.
2. Добавить preview/apply/fallback и versioned theme manifest без загрузки исполняемого кода из темы.
3. Снизить лишние анимации/polling в простое и измерить базовую нагрузку оболочки.
4. Полировать layout на типичных разрешениях и масштабировании Windows.

## Stage 3.24 — Session Performance Reports
- [x] Исправлена совместимость примитивов ресурсов в скомпилированном WPF XAML: `sys:Double` вместо неподдерживаемого `x:Double`.
- [x] Добавлена ограниченная запись CPU/RAM/GPU 3D/VRAM от подтверждения игровой сессии до её завершения.
- [x] До пяти последних завершённых отчётов хранятся только в памяти; CSV сохраняется только по явной команде пользователя.
- [x] CSV использует инвариантный формат, атомарную запись и не содержит названий игр, PID или путей EXE.
- [ ] Windows build/runtime acceptance и проверка корректности sampling cadence.

## Stage 3.25 — Performance Acceptance

1. Проверить восстановление приоритета при закрытии игры, выключении governor, завершении Aether и аварийном выходе.
2. Проверить PID reuse, несколько игр, дочерние процессы, UAC/access denied и изменение приоритета сторонней программой.
3. Измерить FPS/1% lows/frametime в повторяемой одинаковой сцене до/после и не обещать прирост, если эффекта нет.
4. Проверить нагрузку самого Aether при простое, активной игре и видеоплеере.


## Stage 3.26 — Startup Reliability & Diagnostics
- [x] boot.log, `--console`, MessageBox on fatal UI errors.
- [x] Recovery window: normal mode, clear Safe Mode marker, open logs.
- [x] Shell hotkeys F5 / Esc / F1 and health snapshot on load.
- [ ] Windows runtime confirmation that the shell always surfaces a window or recovery UI.

## Правила разработки

- Маленькие инкрементальные этапы, только изменённые файлы и явная база PATCH.
- Каждый этап содержит документацию, focused validator, обновление manifest и отчёт.
- Не удалять пользовательские данные при миграции.
- Не останавливать и не приостанавливать фоновые процессы как способ boost.
- Не включать скрытое массовое снижение CPU priority.
- Не объявлять видео/skin/runtime feature завершёнными до Windows acceptance.
- Статические проверки, C# build и реальные runtime/FPS tests — разные уровни доказательности.

---

## Историческая последовательность разработки

Дальнейшие разделы старой дорожной карты сохранены для понимания ранних решений и технической истории. Приоритеты из этих исторических этапов не переопределяют минимальную продуктовую цель выше.

## Этап 0. Подготовка
- Выбор технологий (C# + WPF или Python + PySide6)
- Создание каркаса проекта по структуре папок
- Базовый полноэкранный window + выход в Windows
- Система настроек и логирования

**Результат:** пустая оболочка, которая запускается и умеет закрываться.

---

## Этап 1. Desktop + Theme Engine (каркас)
- Полноэкранный рабочий стол
- Система Theme Pack
- Реализация первой темы (рекомендуется Warface — самая «чистая» для отладки)
- Смена темы
- Базовые шрифты, цвета, курсор

**Результат:** можно переключать темы, виден пустой стилизованный рабочий стол.

---

## Этап 2. Лаунчер (список)
- Вертикальный список
- Ручное добавление программ/игр
- Категории и избранное
- Запуск процессов
- Сохранение библиотеки

**Результат:** можно добавлять и запускать программы из стилизованного списка.

---

## Этап 3. Автообнаружение игр
- [x] Сканирование Steam libraries
- [x] Сканирование Epic Games по локальным манифестам
- [x] Сканирование VK Play по настроенной папке, GameCenter.ini и ярлыкам
- [x] Единый импорт с защитой от дублей и обновлением устаревших записей
- [x] Базовое обнаружение Battle.net, Ubisoft Connect и EA app по локальным данным установки
- [x] Ограниченное обнаружение Rockstar по записям Windows и известным игровым EXE
- [ ] Расширение каталога игр/EXE для Rockstar и обработка нестандартных региональных/legacy-конфигураций
- [x] Редактирование названия, пути запуска, аргументов, произвольной категории и иконки; скрытие и восстановление записей
- [x] Динамические фильтры пользовательских категорий в боковой панели
- [x] Периодическое фоновое сканирование во время работы Aether с уведомлением в панели синхронизации (включается пользователем; интервалы 15/30/60/120 минут; отмена при закрытии приложения)

**Результат текущего прохода:** единый сканер проверяет Steam, Epic, VK Play, Battle.net, Ubisoft Connect, EA app и Rockstar. Импорт защищён от дублей и сохраняет пользовательские поля. Для нестандартных установок и платформ без надёжного идентификатора запуска предусмотрено ручное добавление; Rockstar-адаптер намеренно не выбирает неизвестные EXE. Обнаружение VK Play работает в режиме best-effort без чтения внутренней базы клиента.

---

## Этап 4. Три полные темы
- Warhammer 40k (полная)
- Crimson (полная)
- Warface (полная)
- Курсоры, загрузочные экраны, текстуры, символика
- Звуки (выключены по умолчанию)

**Результат:** все три темы полностью рабочие и атмосферные.

---

## Этап 5. Интеграции
- Steam Adapter (borderless + рамка)
- Discord Adapter
- Cent Browser Adapter
- Быстрые ссылки браузера
- Базовый виджет Яндекс.Музыки

**Результат:** все ключевые приложения открываются в оформлении темы.

---

## Этап 6. Геймерские функции и оптимизация
- Профили производительности
- Мониторинг ресурсов (CPU/RAM и best-effort GPU 3D/VRAM; температура ещё требует отдельного vendor/OEM-адаптера)
- Авто-оптимизация при запуске игры
- [x] История завершённых игровых сессий и накопление игрового времени
- [x] Монитор процессов по каталогу игры для запусков через URI магазинов и прямые EXE
- [x] Контрольные точки активных сессий и ограниченное восстановление после аварийного завершения
- [ ] Полный режим «Только игра» по FR-G4 — базовое сворачивание оболочки и пауза её фоновой активности реализованы в Stage 3.8.6; полноценное системное освобождение ресурсов и измерение эффекта ещё не реализованы
- [x] Идентичность игрового процесса учитывает PID + UTC-время создания; PID reuse не считается тем же экземпляром процесса (Stage 3.9)
- [x] Профиль Max применяется после подтверждения пути реального процесса игры, в том числе найденного после URI-запуска; исходный приоритет восстанавливается после выхода процесса (Stage 3.9)
- [x] Добавлен opt-in governor фоновых процессов: только `Normal` → `BelowNormal`, только текущий Windows-сеанс, только после подтверждения игровой сессии (Stage 3.18.23)
- [x] Приоритет игры повышается только для подтверждённого корневого EXE; фоновые процессы не приостанавливаются/не завершаются; rollback привязан к PID + времени создания + пути EXE
- [x] Атомарный rollback-журнал позволяет восстановить фоновые приоритеты после аварийного завершения Aether при следующем запуске
- [ ] Windows-приёмка: проверить реальное повышение приоритета игры, снижение обычных фоновых процессов, сохранность звука/оверлея/клиентов, параллельные игры, выход игры и аварийный рестарт Aether
- Быстрые действия

**Результат текущего прохода:** Aether ведёт локальную историю игровых сессий, периодически фиксирует время в settings.json и при следующем запуске закрывает прерванные сессии с оценкой только последнего короткого интервала. Мониторинг процессов по каталогу установки работает best-effort и требует проверки на реальных играх/клиентах Windows.

---

## Этап 7. Полировка и стабильность
- Обработка ошибок интеграций
- Настройки
- Горячие клавиши
- Производительность самой оболочки
- Документация и финальное ТЗ-соответствие

**Результат:** версия 1.0, готовая к повседневному использованию.

---

## Порядок приоритетов внутри этапов

1. Сначала стабильность и базовая функциональность
2. Потом атмосфера и темы
3. Потом удобные геймерские фичи
4. В последнюю очередь — «вау»-эффекты

Каждый этап должен заканчиваться тем, что программу уже можно запускать и чем-то пользоваться.


## Stage 3.5 — Unified library metadata and multi-store identity

- Steam Store metadata can be refreshed on demand through the public App Details endpoint; returned description, developer/publisher, genres and header artwork are cached locally.
- Metadata refresh is sequential, bounded to 40 entries per run, uses a 12-second HTTP timeout, and does not require an API key.
- Other stores continue to provide discovery and launch data; no unsupported metadata API is assumed for them.
- Exact normalized game-title matches across different stores are grouped into one library card only when the match is unambiguous (at most one candidate per source); all store launch options are retained. Ambiguous same-title entries remain separate, and different edition names are not fuzzy-matched.
- A right-click menu lets the user choose the default store or an alternate store.
- Manual library ordering is persisted and can be changed with the Move Up/Move Down actions.
- Steam artwork is downloaded to `%LOCALAPPDATA%\Aether\Cache\Artwork`; metadata is refreshed every 21 days or when artwork is missing.


## Stage 3.6 — статистика, расширенные фильтры и массовое управление

- Добавлено отдельное окно игровой статистики: общее учтённое время, текущая неделя, текущий месяц, топ игр и активность по дням за последние семь дней.
- Добавлены фильтры библиотеки по магазину (включая альтернативные способы запуска) и жанру из метаданных.
- Добавлен множественный выбор и массовые действия: назначение категории, переключение избранного, скрытие/восстановление и удаление.
- Статистика периодов строится по сохранённым сессиям (до 200 последних); суммарное время по играм строится по накопленным счётчикам библиотеки.


## Stage 3.7 — artwork, GPU telemetry и plugin foundation

- [x] Отдельный `PosterPath` с обратной совместимостью старых настроек; дата последней попытки метаданных сохраняется отдельно, в том числе при неуспешном ответе.
- [x] Поиск Steam vertical library artwork 600×900 в локальном Steam librarycache (включая hash-папки) и публичном CDN; локальный кэш Aether с проверкой размера/типа/сигнатуры.
- [x] Отображение постера в карточке библиотеки с fallback на header artwork/иконку.
- [x] GPU 3D engine utilization и dedicated VRAM через PDH, если драйвер поддерживает counters.
- [x] Контракт `IAetherPlugin`, manifest discovery, opt-in загрузка, lifecycle и отдельные папки данных.
- [ ] Температурные датчики через отдельные vendor adapters (NVAPI/ADL/LibreHardwareMonitor и т.п.) после определения лицензирования и зависимостей.
- [ ] UI-менеджер плагинов, подписи издателей, permissions и изоляция недоверенного кода.

Результат: Aether получает вертикальные постеры и расширенный best-effort мониторинг; локальные доверенные плагины могут подключаться через стабильный минимальный контракт. GPU значения должны отображаться как недоступные, а не как ноль, если PDH не публикует счётчики.


## Stage 3.8 — plugin management and diagnostics

- [x] Графический список локальных плагинов с валидацией manifest и входной DLL.
- [x] Включение/отключение плагинов через атомарное изменение `plugin.json`; применение после перезапуска.
- [x] Небезопасные каталоги, reparse points, некорректные манифесты и отсутствующие DLL отображаются как недоступные для включения.
- [x] Экспорт диагностического отчёта с версиями среды, агрегатами библиотеки, источниками, счётчиками оборудования и числом плагинов.
- [x] Отчёт не включает названия игр, полные пути, учётную запись Windows, `settings.json` или логи.
- [ ] Проверить поведение на Windows с реальными DLL-плагинами, включая зависший InitializeAsync/ShutdownAsync.
- [ ] Полная компиляция WPF и проверка установщика.


### Stage 3.8.1 — Startup Recovery

- Removed implicit `StartupUri` construction; `App` creates the shell inside a guarded startup boundary.
- Added a code-only recovery window that remains available when primary XAML or shell construction fails.
- Added global dispatcher, process-domain, and unobserved-task exception logging.
- Added isolated shell startup steps so optional modules do not close the whole application.
- Added automatic safe mode after an unclean previous exit, plus `--safe-mode` and `--normal-mode` switches.
- Added `start-safe.bat`, persistent console output after normal launcher exit, and a PowerShell validation/smoke-test script.

### Stage 3.8.5 — Windows regression coverage

- [x] Added an isolated regression runner without third-party NuGet dependencies.
- [x] Added a two-variable test-only data-root override; normal launches keep using `%LOCALAPPDATA%\\Aether`.
- [x] Added scenarios for fresh defaults, settings normalization, corrupt/oversized primary recovery, newer temporary-file recovery, interrupted startup markers, bounded recovery of an interrupted game session, history limits, invalid plugin manifests, plugin path traversal, and logger rotation.
- [x] Added a PowerShell runner and integrated it into Aether Doctor.
- [ ] Execute the regression suite on Windows with the .NET 8 SDK and fix any runtime failures before declaring the suite green.

The regression runner must use a unique temporary data directory and delete it on exit. It must never modify the real Aether profile. Static source validation is useful but does not replace execution of these Windows tests.


## Stage 3.8.6 — базовая реализация режима «Только игра» (FR-G4 пока закрыт частично)

- [x] Добавлен выключенный по умолчанию переключатель режима в боковой панели.
- [x] Режим активируется только при включённой настройке и наличии активной сессии, подтверждённой `GameSessionTracker`.
- [x] На время игры сворачивается окно Aether, останавливаются часы/обновление телеметрии и таймер автоматического сканирования; текущий автоскан отменяется через отдельный связанный токен.
- [x] Монитор игровых процессов и контрольные точки сессий продолжают работать, иначе режим не смог бы обнаружить завершение игры.
- [x] После завершения последней активной сессии таймеры и автосканирование восстанавливаются; окно разворачивается только если его свернул сам режим.
- [x] Безопасный режим не включает эту функцию.

Ограничения: режим работает только для игр, игровые сессии которых Aether обнаружил и отслеживает после запуска из библиотеки Aether. Он не останавливает службы Windows, фоновые процессы пользователя, антивирус, драйверы и сторонние приложения; не меняет приоритеты процессов, реестр, affinity или системные настройки питания. Это режим снижения фоновой активности самой оболочки, а не системный игровой оптимизатор.


## Stage 3.9 — безопасная идентификация и приоритет игровых процессов

- [x] Введён `GameProcessIdentity` на основе PID и UTC-времени создания процесса; повторное использование PID не смешивает две разные жизни процесса.
- [x] Монитор собирает PID, время запуска и полный путь EXE из одного дескриптора процесса. Если время создания прочитать нельзя, кандидат не используется для учёта времени и оптимизации.
- [x] Профиль Max больше не повышает приоритет URI-handler/магазина сразу после `Process.Start`; обработчик протокола не считается игрой.
- [x] Повышение выполняется только для процесса, уже совпавшего с проверенным путём внутри каталога установки или точным EXE. Перед изменением приоритет повторно проверяются PID, время создания и путь.
- [x] Изменение приоритета оформлено как lease: исходный класс восстанавливается только у того же экземпляра процесса и только пока приоритет остаётся `AboveNormal`; при переключении профиля с Max на Normal/Quiet lease также освобождается.
- [x] При исчезновении процесса восстановление откладывается на grace-период; при завершении сессии или закрытии Aether все оставшиеся lease освобождаются.
- [x] Добавлены регрессионные сценарии для повторного использования PID, расхождения времени создания и несовпадающего пути EXE.

Ограничения: мониторинг остаётся best-effort и зависит от доступности `MainModule`/`StartTime` и от того, находится ли EXE игры в известном каталоге. Процессы вне каталога, защищённые процессы, античит и нестандартные bootstrapper-архитектуры автоматически не оптимизируются. Повышение `AboveNormal` не гарантирует прирост FPS и не меняет affinity/план питания. Windows-сборка и запуск regression suite остаются обязательной приёмкой.

## Stage 3.18.23 — связанный игровой boost и обратимое снижение фоновой нагрузки

- [x] Подтверждённый корневой EXE игры получает `AboveNormal` только в профиле Max; старые немедленные повышения процесса, возвращённого `Process.Start`/URI-handler, удалены.
- [x] Переключатель «Снижение фона» видим в интерфейсе, выключен по умолчанию и независим от профиля Max.
- [x] После обнаружения игровой сессии governor снижает только процессы `Normal` до `BelowNormal`, ограничен текущим Windows-сеансом и исключает ОС, Aether, известные игровые клиенты, звук/оверлеи/запись и проверенные game identities.
- [x] Приоритеты привязаны к удерживаемому process handle и PID+creation time; путь EXE и Session ID входят в crash-recovery journal.
- [x] Перед изменением атомарно записывается rollback-журнал; при ошибке записи процесс не меняется. На штатном выходе восстанавливаются только приоритеты, которые всё ещё находятся в `BelowNormal`.
- [x] Несколько одновременно запущенных игр совместно удерживают governor активным; восстановление выполняется после завершения последней сессии.
- [x] При следующем запуске Aether (в том числе Safe Mode) пытается восстановить journal от аварийно завершённого предыдущего запуска.
- [ ] Windows Release build и runtime acceptance на реальных Steam/Epic/VK Play/прочих играх, включая звук/оверлеи/античит, несколько игр, crash/restart и ручное изменение приоритета.

Граница эффекта: `AboveNormal` даёт игре более высокий приоритет планирования CPU, а `BelowNormal` уступает время CPU для обычных фоновых процессов; это не ускоряет GPU и не гарантирует FPS. Не выполняются suspend/terminate, остановка служб, изменение power plan, affinity, реестра, драйверов, антивируса или I/O priority. Оба механизма требуют CPU contention; если игра ограничена GPU/температурой/питанием, измеримого прироста может не быть. Для полной связки требуется включить профиль Max и отдельно переключатель «Снижение фона».


## Stage 3.10 — связывание launcher → child game process

- [x] Снимок Parent PID через Windows Toolhelp API; сбой снимка не ломает прямое сопоставление игровых EXE.
- [x] Потомки связываются только с корнем, который уже независимо подтверждён точным EXE/каталогом установки.
- [x] Связь проверяет PID и UTC-время создания родителя/ребёнка; повторно использованный PID не наследует старую связь.
- [x] Процессы, созданные до запроса запуска, исключаются; глубина обхода ограничена четырьмя уровнями.
- [x] Игнорируемые helper/updater/crash/setup процессы не включаются и обрывают обход через себя.
- [x] Известные identities потомков сохраняются между опросами, чтобы выход bootstrapper между двумя сканированиями не завершал сессию преждевременно.
- [x] Потомки продлевают учёт игровой сессии, но не получают priority lease без отдельного совпадения EXE с каталогом игры.
- [ ] Windows-приёмка: Steam/Epic/VK Play bootstrapper, потомок вне install directory, access denied, быстрый exit родителя, PID reuse и несколько параллельных игровых сессий.

Ограничения: lineage — best-effort связь по снимку дерева, а не гарантия принадлежности процесса игре. Если Toolhelp snapshot или доступ к `MainModule`/`StartTime` недоступен, ancestry не используется. Неизвестные процессы не повышаются по приоритету.


## Stage 3.11 — build acceptance automation and process-lineage boundaries

- [x] Resolver clamps the launch-clock-skew floor instead of allowing `DateTime.Subtract` to underflow near `DateTime.MinValue`.
- [x] Regression coverage includes minimum timestamp, synthetic cyclic ancestry, ambiguous parent PID, invalid depth/count and invalid clock-skew arguments.
- [x] Regression runner performs explicit restore, clean build and a separate `--no-build` execution; a no-build mode is available after a solution-level build.
- [x] Aether Doctor restores/builds the complete solution (application + regression project) and can run the already-built regression executable without repeating compilation.
- [x] Added Windows CI workflow for static validation, .NET 8 restore, Release build and isolated regression suite; regression logs are uploaded as a short-lived artifact.
- [ ] Execute the Windows CI workflow on the repository and resolve any compiler/runtime failures it reports. A local static pass is not equivalent to this acceptance.

The pipeline deliberately does not run the interactive WPF smoke test on hosted CI because it requires an interactive desktop session. Run `tests/Invoke-AetherDoctor.ps1 -Build -RunRegressionTests -RunSmokeTest` manually on a Windows desktop for full acceptance.


## Stage 3.12 — исключительное сопоставление процессов нескольких игр

- [x] Добавлен `GameProcessMatchResolver`: один `GameProcessIdentity` (PID + время создания) может быть назначен не более чем одной активной записи библиотеки.
- [x] Точное совпадение EXE имеет приоритет над совпадением по каталогу; для каталогов выбирается наиболее глубокий путь.
- [x] Явно заданный EXE является строгой целью: остальные EXE из его папки не становятся прямыми корнями этой игры.
- [x] При равной специфичности нескольких целей процесс остаётся без владельца; конфликтующие дубликаты одного identity в снимке также отбрасываются.
- [x] В арбитрации учитывается время запуска: старый процесс не перехватывается более поздней сессией в пересекающемся каталоге.
- [x] Корни, назначенные другой игре, исключаются из дерева потомков текущей сессии.
- [x] Добавлен общий краткоживущий снимок процессов на базе монотонных часов, чтобы параллельные мониторы не дублировали системное перечисление.
- [x] PID+creation-time фиксируется до чтения `MainModule`; ранее подтверждённая игра может сохранить сессию при временном отказе доступа к пути EXE, но этот fallback не разрешает priority boost. Запоминается не более 128 прямых процессов.
- [x] Нормализация пути сохраняет разделитель корня диска; расчёты допуска времени защищены от underflow.
- [x] Регрессионные сценарии покрывают вложенные каталоги, точный EXE, sibling-prefix, helper-процессы, неоднозначные цели, дублирующийся identity и старый процесс.
- [ ] Windows-приёмка: параллельный запуск Steam/Epic/VK Play, быстрый выход bootstrapper, несколько игр из вложенных каталогов и проверка итоговой истории.

Ограничения: распределение основано на наблюдаемом пути EXE и времени создания процесса. Если Windows не даёт прочитать `MainModule`/`StartTime`, кандидат пропускается. Неоднозначные совпадения намеренно теряются, а не угадываются. Статические проверки не заменяют Windows build и запуск regression suite.


## Stage 3.13 — безопасное чтение манифестов Steam/Epic и fixture-приёмка

- [x] Регулярные выражения для Steam VDF заменены ограниченным парсером с поддержкой вложенных объектов, комментариев, кавычек и escape-последовательностей.
- [x] `libraryfolders.vdf` поддерживает старые строковые и новые объектные записи; одинаковые библиотеки дедуплицируются сканером.
- [x] Steam проверяет `appid` против имени файла, ограничивает размер VDF/ACF и число библиотек/манифестов, запрещает абсолютный или traversing `installdir` за пределы `steamapps/common`.
- [x] Epic scanner имеет детерминированную точку входа для фикстур, ограничивает размер/число `.item` и проверяет root JSON, тип/статус записи, существование EXE и его нахождение внутри install directory.
- [x] Добавлены Windows regression scenarios для legacy/modern Steam libraries, комментариев/escape, malformed/oversized/deep VDF, AppID mismatch, traversal и Epic manifest acceptance/rejection.
- [ ] Выполнить regression suite и полный Release build на Windows; отдельно провести приёмку на реальных клиентах Steam и Epic с разными библиотеками и играми.

Статическая валидация проверяет структуру/контракты исходников и наличие fixture-тестов. Она не исполняет C#-код на этой Linux-среде и не заменяет Windows build или live-store acceptance.


## Stage 3.14 — сохранность библиотеки и fail-closed импорт

- [x] Сопоставление существующей записи по provider key, launch URI и install path теперь требует ровно одного совпадения среди основных и альтернативных способов запуска. Дублированная идентичность не выбирает произвольную запись.
- [x] Legacy fallback по паре source + title разрешён только при единственном совпадении; несколько одноимённых записей одного магазина пропускаются без перезаписи.
- [x] Межмагазинное объединение по нормализованному названию блокируется при конфликтующих известных developer/publisher или пользовательских категориях. Такое совпадение остаётся отдельной записью, пока пользователь не разрешит неоднозначность вручную.
- [x] При допустимом объединении ID ссылок в активных сессиях, истории и legacy Favorites remap выполняется в той же операции, что и изменение библиотеки.
- [x] Добавлена безопасная перенумерация SortOrder при достижении `int.MaxValue`, без арифметического переполнения.
- [x] Регрессионные фикстуры покрывают неоднозначные legacy titles, повторяющиеся provider keys, конфликт metadata/category, перенос запуска магазина, play time, favorite/hidden, session/history/favorite references и переполнение SortOrder.
- [ ] Выполнить Windows Release build и regression executable; затем проверить повторное сканирование и сохранность вручную изменённых записей на реальной пользовательской библиотеке.

Ограничение: конфликтующие одноимённые записи намеренно не объединяются автоматически. Это может оставить несколько карточек до ручного решения, зато не уничтожает различающиеся пользовательские категории или metadata. Статические проверки не заменяют запуск C# regression suite на Windows.


## Stage 3.15 — безопасный обход VK Play и устойчивость дополнительных сканеров

- [x] Добавлен общий `ScannerPathSafety`: нормализация требует абсолютный путь, сохраняет drive root и UNC share root; containment проверяет границу каталога, не допуская sibling-prefix совпадения.
- [x] VK Play получает детерминированный `ScanFromRoots` для тестовых фикстур без обращения к реестру, GameCenter.ini, Start Menu и COM. Production scan использует тот же общий обход.
- [x] Рекурсивный обход VK Play исключает reparse-point дочерние каталоги, повторно проверяет их непосредственно перед обработкой и исключает reparse-point файлы EXE/ярлыков.
- [x] Общий набор обнаруженных target paths используется при сканировании корней и последующей обработке ярлыков, чтобы одна игра не импортировалась дважды из двух каналов обнаружения.
- [x] Ubisoft Connect и EA app резервируют повторяющийся ID/каталог только после успешной проверки записи; повреждённая или неполная запись не скрывает следующую валидную запись из другого registry view/key.
- [x] Чтение registry value names ограничено 128 значениями на ключ; отмена операции из вложенного цикла передаётся вызывающему коду, а не записывается как обычная ошибка.
- [x] Добавлены regression fixtures для drive/share-root normalization, path containment, ambiguous VK Play executable choice, duplicate roots, cancellation и reparse-point directory/file handling (symlink portions are conditional on Windows permissions).
- [ ] Windows acceptance: выполнить Release build/regression suite; провести тест с реальной установкой VK Play GameCenter, junction в игровой папке, несколькими EXE, Start Menu shortcuts и Ubisoft/EA registry entries.

Ограничения: явно переданный пользователем root разрешён как точка входа даже если сам он является reparse point; сканер не следует по reparse descendants. Условные symlink-фитстуры могут быть пропущены при отсутствии прав на создание ссылок. Проверка путей лексическая и не является гарантией против гонки замены файловой системы между проверкой атрибутов и открытием файла. Статическая валидация не заменяет Windows build и запуск C# regression suite.

## Stage 3.16 — multi-store discovery diagnostics and Battle.net schema validation

- [x] Общий `StoreScanRegistration` валидирует source key и source tags; дублирующие/некорректные регистрации не запускаются.
- [x] `ScanSources` изолирует исключения адаптеров, сохраняет `Completed`/`Failed`/`Canceled`, число принятых/отклонённых результатов и длительность; отмена передаётся наружу.
- [x] UI синхронизации показывает имена магазинов, чьи сканеры завершились ошибкой.
- [x] Battle.net protobuf parser следует полям `ProductInstall` / `UserSettings` / `CachedProductState` / `BaseProductState`, включая явный `installed` flag; отсутствие флага не считается установленной игрой.
- [x] `ProductInstall.settings` рассматривается как singular optional message, duplicate settings отклоняются; malformed protobuf и неправильные wire types приводят к отказу от базы целиком.
- [x] Battle.net чтение ограничено по размеру и выполняется через один файловый дескриптор; dedup product code фиксируется только после подтверждения установленного продукта и допустимого каталога.
- [x] Ubisoft Connect, EA app и Rockstar имеют fixture entry points; production registry scan читает Registry64 и Registry32 через API view, с лимитами ключей/значений и поддержкой cancellation.
- [x] Регрессионные фикстуры покрывают installed=true/false/missing, malformed nested state, duplicate singular settings, stale path followed by valid duplicate, provider exception isolation, source mismatch, registry fixture discovery и cancellation.
- [ ] Windows Release build и RegressionTests executable; live acceptance на Battle.net, Ubisoft Connect, EA app и Rockstar с несколькими установленными играми и 32/64-bit registry view.

Источники структуры Battle.net: [product_db.proto schema documentation](https://protodoc.io/ShieldBattery/ShieldBattery/default-package), [Lutris Battle.net integration](https://github.com/lutris/lutris/blob/master/lutris/services/battlenet.py). Это не официальный API-контракт Blizzard; формат считается проверенным по публичной схеме и независимой реализации, но требует фикстуры из реального product.db перед релизом.


## Stage 3.17 — Epic manifest hardening and reparse-point containment

- [x] Добавлен `ScannerPathSafety.IsSafeFileWithinDirectory`: путь должен быть строго внутри install directory; корень, каждый промежуточный каталог и конечный файл проверяются на `ReparsePoint`. Это закрывает лексически корректный путь через junction/symlink-предка.
- [x] Epic manifests directory и сами `.item` файлы проверяются как обычные каталоги/файлы без reparse point.
- [x] Epic JSON разбирается из того же ограниченного файлового handle, для которого проверен размер; заданы `MaxDepth=32`, запрет комментариев и trailing commas.
- [x] Дублирующиеся имена JSON-свойств без учёта регистра отклоняются, чтобы результат не зависел от first/last-wins поведения разных consumers.
- [x] Ограничена длина install path и launch executable; абсолютные пути и Windows alternate data stream syntax отклоняются.
- [x] Стабильная Epic identity строится только при наличии полного bounded tuple `CatalogNamespace + CatalogItemId + AppName`; конфликт одной identity, указывающей на несколько разных EXE, отклоняется.
- [x] Регрессионные сценарии покрывают symlink/junction в промежуточном пути, symlink-манифест, duplicate JSON property names, nested JSON depth overflow и ambiguous catalog identity. Symlink-сценарии условны при ограничении прав Windows.
- [ ] Выполнить Release build и regression executable на Windows 10/11; отдельно проверить на реальном Epic Launcher, сохранив обезличенные `.item` фикстуры установленной версии.

Ограничение: проверка reparse points не является атомарной защитой от гонки подмены файловой системы между проверкой атрибутов и открытием файла. Для локальных Epic manifests используется один файловый handle с `FileShare.Read`, но для строгой защиты от злонамеренного concurrent replacement потребуется handle-based Win32 open с `FILE_FLAG_OPEN_REPARSE_POINT` и проверка атрибутов handle.


## Stage 3.18.2 — handle-based Epic scanner integration

- [x] Epic `.item` manifests открываются относительно первоначально переданного manifest root через `WindowsHandleFileGuard`; чтение выполняется из bounded stream, возвращённого проверенным handle.
- [x] Исходное написание manifest root сохраняется отдельно от пути перечисления, поэтому `Path.GetFullPath` не скрывает `..`/trailing aliases до handle-проверки.
- [x] `LaunchExecutable` проверяется через handle-relative traversal от исходного `InstallLocation`; атрибутный lease удерживается до завершения обработки кандидата.
- [x] Сравнение attribute/read handles переведено с 64-bit `BY_HANDLE_FILE_INFORMATION` индексных полей на полный `FILE_ID_INFO` (64-bit volume serial + 128-bit file ID).
- [x] Regression fixture проверяет reparse-point ancestor как manifest root, так и install root — случай, который проверка только конечного каталога могла пропустить.
- [ ] Windows 10/11 Release build, самостоятельный handle harness и полный Aether regression executable; проверить NTFS и SMB отдельно.
- [ ] Следующим инкрементом подключить VK Play, Steam и дополнительные store adapters, затем свернуть общие вызовы в единый scanner I/O contract.

Ограничение: production-интеграция выполнена только в EpicScanner. Остальные адаптеры пока используют собственные потоки чтения/проверки. `Process.Start` по сохранённой строке EXE — отдельное действие после закрытия validation lease и не гарантирует запуск того же файлового объекта; это не является handle-based process launch.


## Stage 3.18.3 — Steam handle-based manifest reads

- [x] Добавлена абсолютная точка входа `WindowsHandleFileGuard.TryOpenReadFileByPath`: исходный путь делится на volume/share root и компоненты без предварительной нормализации, затем каждый компонент открывается относительно предыдущего handle.
- [x] Steam `libraryfolders.vdf` и каждый `appmanifest_*.acf` читаются из ограниченного guarded stream; `FileInfo` + `File.ReadAllText` заменены проверкой размера открытого объекта и потоковым декодированием с BOM detection.
- [x] Добавлены сценарии для абсолютного пути, traversal до нормализации и отказа от относительного пути в Windows handle harness; существующий Steam fixture теперь проходит через guarded read path.
- [ ] Windows Release build, `Aether.HandleGuard.Tests`, полный regression executable; проверить Steam на NTFS, нескольких library roots и UNC/SMB shares.

Ограничение: перечисление `libraryfolders.vdf`/`appmanifest_*.acf` и каталогов Steam пока выполняется стандартными path-based API; перед каждым чтением файл повторно открывается и проверяется через handle guard. Следующий шаг — handle-relative directory enumeration, затем VK Play и дополнительные store adapters. `Process.Start` по сохранённому Steam AppID URI остаётся отдельной операцией и не является гарантией запуска того же физического файла.

## Stage 3.18.4 — VK Play handle-based source and target validation

- [x] Добавлена абсолютная точка входа `WindowsHandleFileGuard.TryOpenFileHandleByPath` для открытия обычного файла через attribute-only lease без повторного разрешения строкового пути после нормализации.
- [x] `GameCenter.ini` читается через bounded stream с лимитом 1 MiB; размер берётся с открытого handle, а `StreamReader` сохраняет BOM detection.
- [x] Локальный и найденный через registry `GameCenter.exe` импортируется только после успешного handle-based открытия обычного файла с расширением `.exe`.
- [x] `.lnk` открывается и удерживается через `GuardedFileHandle` на всё время чтения через COM `WScript.Shell`, чтобы путь и объект нельзя было заменить/переименовать в процессе операции. Размер ярлыка ограничен 1 MiB.
- [x] Кандидаты `.exe`/`.cmd`/`.bat` и чтение `FileVersionInfo` проверяются при удерживаемом handle lease; абсолютный путь проверяется от volume/share root, включая предков.
- [x] Handle harness покрывает absolute attribute-only open, отказ от traversal/relative input, блокировку rename под lease и отказ от symlink через absolute entry point; VK Play regression fixture подтверждает существующий launch target и сохраняет symlink-тесты.
- [ ] Windows Release build, `Aether.HandleGuard.Tests`, полный Aether regression executable и live acceptance GameCenter/shortcut discovery.

Ограничения: перечисление GameCenter.ini root, Start Menu/Desktop shortcuts и игровых файлов всё ещё выполняется через `FileSystem`/`Directory.Enumerate*`; после перечисления каждый важный файл повторно проверяется и открывается через handle guard. Сам `Process.Start` по сохранённой строке target не удерживает lease до запуска и остаётся отдельной задачей. Проверка COM shortcut использует path-based COM API, но удерживаемый attribute-only lease препятствует rename/delete/write на период чтения; это не доказывает, что COM использовал тот же native handle.


## Stage 3.18.5 — handle-based directory enumeration

- [x] `WindowsHandleFileGuard` открывает абсолютный каталог, проходя от drive/UNC share root по компонентам через уже открытые handles; добавлены проверки обычного каталога на root/intermediate/final component.
- [x] Добавлены `TryValidateDirectoryByPath`, `TryEnumerateDirectoryByPath` и `TryEnumerateDirectoryWithinDirectory`; пустой relative path означает сам root.
- [x] Перечисление выполняется через `NtQueryDirectoryFile` / `FileNamesInformation` в bounded 64-КиБ batch buffer; `NextEntryOffset`, границы записей и UTF-16 `FileNameLength` проверяются до выделения строки.
- [x] Каждое найденное имя открывается относительно того же parent directory handle с `FILE_OPEN_REPARSE_POINT`; reparse points, device objects, некорректные и исчезнувшие записи пропускаются. `FILE_LIST_DIRECTORY` запрашивается только для каталога, который непосредственно перечисляется.
- [x] Добавлены лимит максимального числа записей без частичного результата (API: 1–50 000; VK Play: 20 000 совокупно), проверка лимита до открытия handle и явное распространение `CancellationToken`.
- [x] VK Play переведён с `Directory.EnumerateFiles`, `Directory.EnumerateDirectories` и `Directory.Exists` на guarded directory snapshots для корней, Start Menu/Desktop, ярлыков и candidate EXE traversal.
- [x] Handle harness покрывает absolute/root-relative enumeration, тип/размер, пустой relative root, traversal, абсолютный relative path, обычный файл вместо каталога, неверный лимит до открытия, overflow без частичного snapshot, cancellation, reparse-point root/children.
- [ ] Windows Release build, C# handle harness и полный Aether regression suite; live VK Play acceptance на NTFS, ReFS/SMB где поддерживается.

Ограничение: enumeration возвращает bounded snapshot, а не атомарный снимок каталога при конкурентных изменениях. Каждый опубликованный child был открыт и проверен относительно открытого parent handle, но записи, появившиеся или исчезнувшие во время запроса, могут не попасть в результат. Рекурсивный следующий уровень заново проходит абсолютные компоненты через handle guard. COM `WScript.Shell` и последующий `Process.Start` остаются path-based отдельными операциями.

Подробности: `docs/30_STAGE3_18_5_HANDLE_DIRECTORY_ENUMERATION_RU.md`.

## Stage 3.18.6 — additional-store guarded I/O foundation

- [x] Добавлен `AdditionalStoreHandleGuard.TryReadBattleNetProductDatabase`: absolute handle open, 32 MiB cap, chunked read и cancellation. Возвращённые bytes предназначены для существующего Stage 3.16 protobuf parser.
- [x] Добавлен guarded EA `installerdata.xml` read относительно install root, streaming XML parsing, DTD/external resolver prohibition, character/depth/node/ID caps и cancellation propagation.
- [x] Добавлены handle-validated install-root/executable helpers и disposable executable lease; guarded directory snapshot wrapper доступен дополнительным adapters.
- [x] Добавлены portable parser checks и Windows-only Battle.net/EA/executable-handle fixtures.
- [ ] Подключить helpers в точный Stage 3.16 `AdditionalStoreScanner.cs`, не заменяя его более старой Stage 3.15 версией; исходный Stage 3.16 файл отсутствует в доступной реконструкции.
- [ ] Windows Release build, C# harness, реальный Battle.net product.db / EA installerdata.xml / Ubisoft+Rockstar registry acceptance.

Ограничение: Stage 3.18.6 поставляет production helper API, но не заявляет автоматическое включение этих вызовов в основной store scan pipeline. `Process.Start(path)` всё ещё повторно разрешает путь после обнаружения.


## Stage 3.18.7 — EA XML physical byte limit

- [x] `TryParseEaInstallerData` оборачивает seekable и non-seekable input в `ByteBoundedReadStream`; 4 MiB cap применяется к физическим байтам, а не только к decoded XML characters.
- [x] На границе лимита выполняется дополнительная проверка EOF; если источник содержит хотя бы один лишний байт, parser возвращает отказ и не публикует частичный Content ID list.
- [x] После завершения XML parsing источник дочитывается через тот же byte-limited wrapper; это не позволяет непроверенным trailing bytes остаться за границей контроля.
- [x] Общий node/depth counter учитывает также узлы, читаемые внутри `<contentID>`; `MaxCharactersFromEntities` ограничен конечным значением.
- [x] Portable fixtures покрывают non-seekable UTF-8, UTF-16 byte overflow при количестве символов ниже character limit, partial-result suppression, cancellation during read и caller stream ownership.
- [ ] Исполнить .NET 8 portable harness и Windows handle tests; проверить реальные anonymized EA `installerdata.xml` fixtures.

Ограничение Stage 3.18.6 остаётся: точный Stage 3.16 `AdditionalStoreScanner.cs` отсутствует, поэтому обновлённый EA parser/helper пока не заявляется как автоматически подключённый к live provider scan pipeline.


## Stage 3.18.8 — async EA XML input

- [x] `ByteBoundedReadStream` явно реализует `ReadAsync(byte[], ...)` и `ReadAsync(Memory<byte>, ...)`; все overload используют общий byte counter и одинаковую границу.
- [x] Асинхронная boundary probe проверяет EOF после ровно 4 MiB и передаёт `CancellationToken` в исходный поток.
- [x] Добавлен `TryReadEaInstallerContentIdsAsync` поверх существующего guarded install-root open.
- [x] Добавлен `TryParseEaInstallerDataAsync`; исходный ввод копируется в `MemoryStream` только через bounded wrapper, поэтому дополнительный буфер не превышает 4 MiB.
- [x] XML policy, node/depth caps, Content ID validation и дедупликация повторно используют существующий синхронный parser — отдельная async-реализация правил не создаётся.
- [x] Portable fixtures покрывают short reads, exact cap, byte overflow, отмену уже выполняющегося чтения и отмену до guarded file open, source IOException, отсутствие частичных ID и сохранение caller ownership.
- [ ] Исполнить .NET 8 build и portable harness; Windows handle/runtime acceptance остаётся обязательной отдельной проверкой.

Ограничения: async API пока является stream-level helper и не заявляется как автоматически подключённый к `AdditionalStoreScanner.cs`. XML-разбор после bounded async copy выполняется существующим синхронным parser; он остаётся ограниченным 4 MiB и регулярно проверяет cancellation между XML read-операциями.


## Stage 3.18.9 — async EA boundary cancellation and CI

- [x] Добавлен источник, который отдаёт ровно 4 MiB и блокируется только на однобайтовой EOF probe.
- [x] Проверена отмена во время boundary probe: `OperationCanceledException` не маскируется как EOF/успех, caller-owned stream не закрывается.
- [x] Windows native harness проверяет `TryReadEaInstallerContentIdsAsync` на реальном временном файле, открытом относительно install-root handle.
- [x] Добавлен GitHub Actions workflow: portable .NET 8 suite на Ubuntu и полный native handle harness на Windows.
- [ ] Получить фактический зелёный запуск обоих CI jobs; workflow добавлен, но здесь не выполнялся.
- [ ] Подключить helper к live Battle.net/EA/Ubisoft/Rockstar provider pipeline после восстановления точного Stage 3.16 `AdditionalStoreScanner.cs`.


## Stage 3.18.12 — project audit, plugin hardening and test graph repair

- [x] Добавлен отсутствовавший `tests/Aether.RegressionTests/Aether.RegressionTests.csproj`; regression, handle-guard и scanner integration test projects включены в `Aether.sln`.
- [x] Исправлена root Windows CI цепочка: сначала restore/build solution, затем portable, Windows regression и scanner integration harness.
- [x] `Validate-Aether-Static.py` заменён актуальным cumulative orchestrator; старый неподходящий монолит сохранён как `Validate-Aether-Static-Legacy.py`.
- [x] `PluginManager.GetCatalog()` возвращает валидные и отклонённые кандидаты; ошибочные записи нельзя включить из UI.
- [x] Plugin ID ограничен безопасным ASCII allow-list; bounded manifest read, duplicate JSON key rejection, path traversal/ADS/rooted path rejection, guarded entry/dependency DLL loading and size caps.
- [x] Test plugin/data paths используют изолированный `AETHER_TEST_DATA_DIRECTORY`; добавлены regression checks для path traversal и sentinel file.
- [x] Инициализация плагина выполняется на worker task, per-plugin timeout 10 s и общий startup budget 30 s; shutdown invocation не блокирует вызывающий поток, общий budget 8 s.
- [x] Добавлены root `.gitignore`, подробный аудит `docs/36_FULL_PROJECT_AUDIT_RU.md` и актуализирован plugin security contract.
- [ ] Получить успешный Windows .NET 8 Release build и фактическое исполнение трёх C# harness; authoring environment не содержит .NET SDK/MSBuild/PowerShell.
- [ ] Authenticode/publisher policy и process launch identity остаются отдельными этапами; lease вокруг `Process.Start` не является доказательством запуска того же file object для ShellExecute/UAC/URI.

Подробный анализ и ограничения: `docs/36_FULL_PROJECT_AUDIT_RU.md`.


### Stage 3.18.12 follow-up — asynchronous plugin startup
- [x] Show the WPF shell before plugin discovery/initialization.
- [x] Coalesce concurrent plugin initialization calls into one task.
- [x] Cancel in-flight initialization during shutdown and refuse late plugin registration.
- [ ] Verify first-paint and shutdown behavior on Windows with a deliberately slow test plugin.


## Stage 3.18.13 — asynchronous plugin catalogue and UI responsiveness

- [x] Add `PluginManager.GetCatalogAsync` and run guarded directory enumeration/manifest checks away from the WPF dispatcher.
- [x] Propagate cancellation into native directory enumeration and between plugin catalogue entries.
- [x] Add `PluginManager.SetEnabledAsync`; manifest validation and atomic update run away from the WPF dispatcher.
- [x] Keep synchronous APIs for compatibility, but move the plugin manager window to asynchronous catalogue and toggle operations.
- [x] Cancel superseded refresh requests and ignore stale results; cancel pending window work on close.
- [x] Add regression coverage for async catalogue validation, pre-cancelled catalogue requests and async traversal rejection.
- [ ] Execute the WPF/.NET 8 build and regression harness on Windows; static validation is not runtime proof.

Known boundary: a single 32 KiB manifest read is synchronous and is not interruptible mid-read, but is bounded and checks cancellation before opening and after the read. The legacy synchronous API remains callable by other non-UI consumers; the current manager window no longer calls it.


## Stage 3.18.14 — isolated plugin worker

- [x] Добавлен opt-in `executionMode=isolated` с сохранением `inProcess` для старых манифестов.
- [x] Создан versioned bounded JSON IPC с `CurrentUserOnly` named pipe и per-launch capability token.
- [x] Плагин и его managed зависимости загружаются в отдельном процессе через guarded handles.
- [x] Worker назначается в kill-on-close Job Object; host контролирует lifecycle и завершение process tree.
- [x] Добавлена protocol regression проверка roundtrip/oversize/truncated header.
- [ ] Исполнить Release build и regression harness на Windows; проверить named pipe auth, worker crash, shutdown timeout и job cleanup.
- [ ] Добавить отдельный IPC API для команд/событий без доступа к WPF singleton-ам главного процесса.
- [ ] Исследовать restricted token/AppContainer; текущий worker не является sandbox.


## Stage 3.18.14 follow-up — worker resource accounting

- [x] Add a 1 GiB per-process memory limit to isolated plugin workers using `JOB_OBJECT_LIMIT_PROCESS_MEMORY`.
- [x] Keep `KILL_ON_JOB_CLOSE` and fail closed if Job Object setup or assignment fails.
- [x] Treat non-zero worker exit codes, IPC loss and shutdown timeout as plugin stop failures rather than success.
- [x] Add Stage 3.18.14 focused validator to the canonical cumulative `Validate-Aether-Static.py` entrypoint.
- [ ] Execute Windows Release build and the end-to-end isolated worker regression on Windows CI.


## Stage 3.23 — визуальные пакеты тем

Реализованы три визуальных профиля (Warhammer 40k, Crimson, Warface), загрузка ограниченных data-only `palette.json`, пользовательские overrides в `%LOCALAPPDATA%\Aether\Themes`, валидация схемы/цветов/шрифтов/размеров и безопасный fallback на встроенную палитру. Оформление применяется к оболочке, игровым карточкам, GSMTC-виджету и WebView2-видеоплееру. Универсальный импорт архивов с фоновыми изображениями/звуками/layout пока остаётся отдельной возможностью и не заявляется как реализованный.
