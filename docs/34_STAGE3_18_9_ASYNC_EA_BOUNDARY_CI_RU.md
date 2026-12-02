# Stage 3.18.9 — отмена на границе EA XML и исполняемая CI-проверка

## Цель

Stage 3.18.8 добавил bounded async input, но отдельный граничный сценарий оставался непроверенным: поток может отдать ровно 4 MiB, после чего зависнуть на однобайтовой EOF probe. Cancellation должна дойти именно до этого чтения, а parser не должен закрывать принадлежащий вызывающему коду источник.

## Реализовано

- Добавлен `BoundaryProbeCancellationStream`: он отдаёт валидный документ ровно до `MaxEaInstallerDataBytes`, сигнализирует о начале EOF probe и блокирует её до отмены.
- Portable async-тест отменяет операцию во время probe и проверяет, что `OperationCanceledException` выходит наружу, а исходный поток остаётся читаемым.
- Windows harness дополнен end-to-end fixture для `TryReadEaInstallerContentIdsAsync`: реальный временный `installerdata.xml` открывается через guarded install-root handle, затем читается async parser.
- Добавлен GitHub Actions workflow с двумя jobs: portable .NET 8 на Ubuntu и native handle suite на Windows. Оба запускают один и тот же test project; Windows job дополнительно исполняет Win32 сценарии из harness.

## Проверки

- Stage 3.18.8 cumulative validator выполняется из нового focused validator.
- Новый validator проверяет C# lexical delimiters, XML проекта, структуру workflow, наличие boundary-probe cancellation test, Windows async handle fixture и SHA-256/размеры payload.
- `git diff --check`, применение patch к чистому Stage 3.18.8 baseline и ZIP CRC проверяются при сборке пакета.

## Ограничения

- В текущей authoring-среде нет `dotnet`, `csc`, `mcs` или MSBuild; реальная компиляция и C# execution здесь не заявляются. Новый CI workflow обеспечивает выполнение после push/PR, но до фактического запуска workflow это не является runtime PASS.
- Полный `AdditionalStoreScanner.cs` Stage 3.16 недоступен. Поэтому helper не подключается путём замены scanner на Stage 3.15 и live provider integration по-прежнему не заявляется.
- Windows job не заменяет тестирование реальных установок EA/Battle.net/Ubisoft/Rockstar и не подтверждает поведение на NTFS/SMB в производственных средах.

## Критерии приёмки

1. На portable job проект собирается и все portable sync/async fixtures завершаются с exit code 0.
2. На Windows job дополнительно выполняются реальные handle-based fixtures, включая async EA read.
3. Boundary-probe cancellation не превращается в успех/EOF и не закрывает caller-owned stream.
4. Реальный `AdditionalStoreScanner` integration будет отдельным этапом после получения точного Stage 3.16 source.

## Применение

Пакет рассчитан на точное кумулятивное дерево Stage 3.18.8. Из корня репозитория:

```powershell
git apply --check Aether-0.9.0-stage3.18.9-async-ea-boundary-ci.patch
git apply Aether-0.9.0-stage3.18.9-async-ea-boundary-ci.patch
```

Если `git apply --check` сообщает о конфликте, не применяйте ZIP поверх изменённых файлов вслепую: сначала сравните локальные версии `Program.cs` и `AdditionalStoreHandleGuardPortableTests.cs` с базой Stage 3.18.8 и перебазируйте изменения.
