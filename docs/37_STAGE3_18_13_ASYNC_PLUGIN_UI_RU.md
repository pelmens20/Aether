# Stage 3.18.13 — асинхронный каталог плагинов и отзывчивость UI

## Причина

Stage 3.18.12 вынес startup discovery/initialization плагинов на worker task, но окно «Менеджер плагинов» продолжало вызывать `GetCatalog()` и `SetEnabled()` из WPF event handlers. Эти методы выполняли native directory enumeration, bounded manifest reads и атомарную запись `plugin.json` синхронно. На медленном или сетевом/нагруженном файловом томе это могло блокировать dispatcher при открытии, обновлении и переключении плагина.

## Реализация

- `GetCatalogAsync(CancellationToken)` запускает формирование каталога на worker thread. Токен передаётся в `TryEnumerateDirectoryByPath` и проверяется между plugin folder entries и после чтения каждого ограниченного манифеста.
- `SetEnabledAsync(id, enabled, token)` выносит повторное обнаружение/валидацию и атомарную замену манифеста из UI thread. Синхронные API сохранены для совместимости.
- `PluginManagerWindow` использует только async API для refresh/toggle. Закрытие окна отменяет активные операции; новый refresh отменяет предшествующий и применяет только последний результат.
- Переключение блокируется от повторного запуска, показывает ошибку только пока окно открыто и после успешной записи обновляет список через асинхронный каталог.
- Regression harness проверяет сохранение статуса отклонённого plugin в async-каталоге, предварительную отмену запроса и отсутствие path traversal при async toggle.

## Проверки

- Cumulative `Validate-Aether-Static.py` запускает новый Stage 3.18.13 focused validator после предыдущих этапов.
- Проверяются сигнатуры async API, propagation токена, отсутствие sync API в UI event flow, отмена superseded refresh, регрессии и C# lexical delimiters.
- Полная компиляция и C# harness не выполнены в текущем окружении: отсутствуют .NET SDK/MSBuild и Windows runtime.

## Границы

- Чтение одного `plugin.json` остаётся синхронным, но ограничено 32 KiB; cancellation проверяется до open и после read. Native enumeration остаётся cancellable.
- Асинхронность не делает сторонний плагин песочницей.
- Legacy sync API остаётся доступен сторонним вызовам; UI менеджера использует только async variants.

## Приёмка на Windows

1. `python tests/Validate-Aether-Static.py`
2. `dotnet restore Aether.sln`
3. `dotnet build Aether.sln --configuration Release --no-restore`
4. `dotnet run --project tests/Aether.RegressionTests/Aether.RegressionTests.csproj --configuration Release --no-build`
5. Открыть Plugin Manager с большим каталогом и проверить, что окно реагирует во время Refresh/Toggle.
6. Запустить Refresh несколько раз подряд, закрыть окно во время чтения каталога и подтвердить отсутствие позднего обновления/исключения dispatcher.
