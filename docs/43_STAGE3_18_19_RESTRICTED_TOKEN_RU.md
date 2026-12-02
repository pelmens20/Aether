# Stage 3.18.19 — Restricted Token для Plugin Worker

## Цель

Plugin Worker теперь создаётся не обычным `Process.Start`, а через Windows API с первичным токеном, полученным `CreateRestrictedToken` из токена текущего процесса. Применяются `DISABLE_MAX_PRIVILEGE` и `LUA_TOKEN`. Процесс создаётся приостановленным, до выполнения его primary thread назначается в Job Object с лимитом памяти и `KILL_ON_JOB_CLOSE`.

## Последовательность запуска

1. Host формирует `ProcessStartInfo` с отдельным allowlist окружения и аргументов.
2. Launcher проверяет абсолютный путь к exe, существование файла и рабочей папки, запрещает shell execution, перенаправленные стандартные потоки и сырой `Arguments`.
3. Launcher открывает собственный process token с минимально необходимыми правами.
4. `CreateRestrictedToken` создаёт restricted primary token с `DISABLE_MAX_PRIVILEGE | LUA_TOKEN`.
5. Launcher проверяет тип токена через `GetTokenInformation` (только primary token), затем его содержимое: никакая привилегия, кроме `SeChangeNotifyPrivilege`, не должна быть включена; встроенная группа Administrators, если присутствует, должна иметь deny-only, а не enabled атрибут.
6. `CreateProcessAsUserW` создаёт процесс с `CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT`, без наследования произвольных handles.
7. Host назначает suspended child в Job Object.
8. Только после успешного назначения Job Object launcher вызывает `ResumeThread`.

Если любое обязательное действие завершается ошибкой, worker не запускается. Обычный `Process.Start` fallback отсутствует.

## Важное уточнение об IsTokenRestricted

`IsTokenRestricted` проверяет только наличие списка restricting SIDs. Если `CreateRestrictedToken` вызван с `DISABLE_MAX_PRIVILEGE` и `LUA_TOKEN`, но без `SidsToRestrict`, `IsTokenRestricted` может вернуть `FALSE`, хотя токен создан функцией `CreateRestrictedToken`. Поэтому этот этап проверяет именно фактически применённое ограничение привилегий и deny-only состояние Administrators, а не трактует `IsTokenRestricted` как универсальный признак. Это также не включает дополнительный restricting SID: такой SID изменил бы правила доступа к файлам, Named Pipe и другим объектам, требуя отдельного ACL provisioning.

## Границы защиты

Restricted Token — существенное уменьшение полномочий, но **не является полноценной песочницей**. В этой реализации нет AppContainer, отдельной учётной записи, отдельного desktop/window station, низкого integrity level, отдельной сетевой политики или restricting-SID ACL isolation. Процесс остаётся в контексте того же пользователя; доступ, разрешённый пользовательским DACL, не исчезает автоматически.

Windows рекомендует для приложений с restricted token использовать отдельный desktop, чтобы ограничить взаимодействие с непривилегированными приложениями через оконные сообщения. В текущем этапе это не реализовано, поэтому нельзя считать GUI/window-message boundary изолированным. Worker должен рассматриваться как сниженный по привилегиям процесс, а не как безопасное исполнение полностью недоверенного кода.

`CreateProcessAsUserW` может требовать `SE_INCREASE_QUOTA_NAME`. Для restricted-версии собственного primary token `SE_ASSIGNPRIMARYTOKEN_NAME` не требуется, однако нехватка иных необходимых привилегий может привести к отказу запуска. Такой отказ является fail-closed; автоматически запускать worker с исходным токеном запрещено.

## Проверки

`tests/Validate-Aether-Stage31819.py` проверяет статическую последовательность и наличие Windows runtime test harness. Windows harness запускает отдельный дочерний процесс через production launcher, назначает его в Job Object до resume и независимо проверяет токен внутри child process.

На Linux-подготовительной машине нельзя выполнить .NET Windows-target build, `CreateProcessAsUserW`, Named Pipe и Job Object runtime. Эти проверки выполняются Windows CI workflow; отсутствие локального Windows runtime не трактуется как PASS.

## Следующие шаги

1. Windows CI: проверить `CreateProcessAsUserW` на стандартной учётной записи и на elevated account, фиксируя точный Win32 error при отказе.
2. Добавить Windows тесты для отказа CreateProcessAsUser, неудачного AssignProcessToJobObject и гарантированного завершения suspended child.
3. Отдельным этапом реализовать AppContainer profile и ACL provisioning для exe/runtime, plugin read-only files, plugin data, temp directory и Named Pipe.
4. Рассмотреть отдельный desktop/window station и ограничения взаимодействия с GUI.
5. До успешных Windows runtime тестов не объявлять worker изолированной песочницей.
