# Stage 3.18.8 — асинхронный ввод EA installer XML

## Цель

Stage 3.18.7 ограничил физические байты для синхронного потока. Следующий шаг закрывает асинхронный контракт: вызывающий код не должен получать другой путь чтения, который обходит лимит или теряет отмену во время I/O.

## Реализовано

- `ByteBoundedReadStream` явно переопределяет `ReadAsync(byte[], offset, count, CancellationToken)` и `ReadAsync(Memory<byte>, CancellationToken)`.
- Оба overload используют общий счётчик `_bytesRead`; возвращённое источником количество проверяется на соответствие запрошенному диапазону.
- При достижении 4 MiB выполняется асинхронная однобайтовая EOF probe. При наличии лишнего байта генерируется тот же `ByteLimitExceededException`; при EOF дальнейшие граничные проверки не повторяются.
- В probe и обычные асинхронные чтения передаётся исходный `CancellationToken`. Состояние EOF фиксируется только после подтверждённого EOF, поэтому отмена или ошибка probe не маскируется как конец потока.
- `TryReadEaInstallerContentIdsAsync` повторно использует существующий `WindowsHandleFileGuard.TryOpenReadFileWithinDirectory`, проверяет заявленную длину и закрывает только полученный им handle stream.
- `TryParseEaInstallerDataAsync` читает вход через bounded wrapper в `MemoryStream`. Физический буфер не может вырасти выше 4 MiB плюс внутренние накладные расходы `MemoryStream`; `CopyToAsync` доходит до EOF и тем самым проверяет границу до публикации результатов.
- Далее вызывается существующий `TryParseEaInstallerData`, чтобы сохранить единые XML настройки, запрет DTD, лимиты глубины/узлов, валидацию Content ID и дедупликацию. Дополнительная копия не создаёт независимую реализацию XML-политики.
- Поток вызывающего кода не закрывается. При ошибке чтения, cancellation или overflow возвращается пустой список Content ID; cancellation пробрасывается как `OperationCanceledException`.

## Регрессионные сценарии

1. Non-seekable источник с короткими чтениями по 7 байт.
2. Валидный XML ровно 4 MiB, завершающийся на точной границе лимита.
3. Тот же документ с дополнительным байтом — отказ и пустой Content ID list.
4. Отмена уже выполняющегося async read: источник получает тот же token.
5. IOException после передачи фрагмента, содержащего потенциальный Content ID — отказ без частичного результата.
6. Проверка, что переданный поток остаётся открытым после async parsing.
7. Отмена до guarded file open не инициирует файловую операцию.

## Проверки и ограничения

- Добавлен focused validator Stage 3.18.8: проверяет API контракты, async tests, XML проекта и C# lexical delimiters; повторно запускает Stage 3.18.6 focused validator.
- В текущей authoring-среде `dotnet`, `csc` и MSBuild не установлены, поэтому компиляция и исполнение C# не подтверждены.
- Windows native handle tests и реальные EA installerdata.xml fixtures не выполнялись.
- Async метод пока является stream-level helper; интеграция в live `AdditionalStoreScanner.cs` не заявляется из-за отсутствия точного Stage 3.16 адаптера.
- Асинхронным является I/O источника. XML policy повторно использует существующий синхронный parser на bounded memory buffer, чтобы не создавать расхождение между sync и async поведением. Размер входа ограничен 4 MiB, cancellation проверяется на каждом XML reader шаге.
