# Вердикт готовности Aether 1.0.2 · Stage 3.28 (GUI/video pass)

## Короткий ответ

| Часть | Статус |
|---|---|
| **Техническая (код)** | **Готова** — модули, API, static PASS, старт/recovery/hotkeys/chrome |
| **Функциональная (на ПК)** | **Ждёт Windows-приёмки** — здесь не проверялась |

Код закрыт для authoring-этапа. Продукт считается **полностью готовым к использованию** только после чеклиста на Windows ниже.

## Финальный code pass (этот пакет)

- Stage 3.28: запуск без консоли; Aether не сворачивается при запуске игры/потере фокуса
- Title bar: drag (окно Normal), double-click maximize/restore
- Кнопки свернуть / закрыть
- Hotkeys F5 / Esc / F1 восстановлены и работают без двойного подтверждения
- Quick health на старте, full health по F1
- Recovery: Safe/Normal/сброс маркера
- Regression API surface для сканеров

## Чеклист приёмки (ваша Windows)

```
[ ] dotnet build .\src\Aether\Aether.csproj -c Release
[ ] Start-Aether.vbs → окно Shell видно, без cmd/PowerShell
[ ] F5 сканирует / ручное добавление игры
[ ] Запуск игры
[ ] Тема переключается
[ ] Музыкальный пульт (если играет Яндекс Музыка)
[ ] Видео (нужен WebView2 Runtime)
[ ] Esc / ✕ — выход с подтверждением
[ ] kill процесса → Start-Aether.vbs снова показывает окно
[ ] F1 → diagnostic-latest.txt
```

Если все пункты ✓ — функциональная часть тоже **готова**.
