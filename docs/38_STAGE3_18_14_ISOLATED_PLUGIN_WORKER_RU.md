# Stage 3.18.14 — изолированный worker для плагинов

## Цель

Добавить opt-in запуск плагинов в отдельном процессе, чтобы зависание/авария расширения не удерживали главный процесс Aether, а host мог завершить worker вместе с его дочерними процессами. Старые манифесты сохраняют `inProcess` для обратной совместимости.

## Реализация

- `plugin.json` получает поле `executionMode`: `inProcess` или `isolated`. Неизвестные значения fail-closed; отсутствующее поле по умолчанию означает `inProcess`.
- Worker запускается повторно тем же `Aether.exe` в режиме `--plugin-worker`; worker mode не создаёт ShellWindow, mutex, не загружает и не сохраняет host settings.
- Host создаёт CurrentUserOnly named pipe с непредсказуемым именем и случайным 256-bit capability token, который передаётся дочернему процессу через environment, а затем удаляется в worker до загрузки плагина.
- IPC использует versioned JSON envelopes, 4-byte little-endian framing и предел 64 KiB. Обрывы/частичные header/payload и большие сообщения отклоняются.
- Worker повторно проверяет ID, каталог плагина/данных, entry DLL и managed зависимости; DLL читаются через `WindowsHandleFileGuard`.
- Worker назначается в kill-on-close Windows Job Object. При штатном завершении передаётся Stop; по превышении бюджета завершается process tree/job.
- Режим отображается в Plugin Manager. Добавлен portable protocol regression test для roundtrip, oversized frame и truncated header.

## Совместимость

Старые плагины остаются in-process, если в их манифесте нет `executionMode`. Новые плагины могут использовать `isolated`. Плагины, которым нужен прямой доступ к главному WPF окну или статическим host singleton-ам, должны пока работать in-process; отдельный UI/event IPC API здесь не вводится.

## Ограничения

Это process/fault isolation, но не sandbox. Worker имеет тот же Windows user token и потенциально тот же доступ к пользовательским данным. Named pipe CurrentUserOnly и capability token защищают канал от случайных локальных подключений, но не от злонамеренного кода под тем же пользователем. Для снижения привилегий потребуются restricted token/AppContainer и отдельные ACL — не реализовано. Автоматический restart worker не реализован.

## Проверки

- Статический validator проверяет worker branch в `App.OnStartup`, отсутствие host settings lifecycle в worker, протокол, named pipe, Job Object kill-on-close, mode validation и shutdown integration.
- C# regression harness включает тест framed protocol: roundtrip, размер выше 64 KiB и усечённый header.
- .NET build, C# execution и Windows named-pipe/job-object acceptance должны выполняться на Windows CI; статические проверки не подменяют эти тесты.


## Дополнительные ограничения процесса (revision 2)

- Worker помещается в Windows Job Object с `KILL_ON_JOB_CLOSE`: завершение хоста закрывает job и завершает worker вместе с его дочерними процессами.
- Для worker установлен отдельный лимит private process memory 1 GiB (`JOB_OBJECT_LIMIT_PROCESS_MEMORY`). При невозможности создать/настроить job или назначить процесс worker не запускается: режим работает fail-closed.
- Ненулевой exit code worker теперь считается ошибкой остановки; timeout и потеря IPC не отображаются как успешное выключение плагина.
- Лимит памяти применяется только к opt-in isolated workers; legacy `inProcess` плагины не меняют режим работы.
- Это ограничение ресурсов, но не security sandbox: worker по-прежнему запускается под тем же пользовательским токеном и может обращаться к доступным этому пользователю ресурсам.
