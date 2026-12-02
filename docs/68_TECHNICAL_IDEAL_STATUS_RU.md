# Технический идеал — финальный статус

**Статус кода:** идеален для authoring-этапа (static PASS, модули и API закрыты).  
**Статус продукта на ПК:** требует однократной Windows-приёмки.

## Закрыто в исходниках
- WPF shell, Safe Mode, recovery, hidden VBS launcher, `--normal-mode`, boot.log (console attachment removed in Stage 3.28)
- Библиотека + сканеры магазинов + handle-guard
- Темы, GSMTC, WebView2 (код), governor, Max boost, CSV reports
- Hotkeys F5/Esc/F1, title bar chrome, quick/full health
- Regression API, documentation, validators PASS

## Осталось только на вашей Windows (не в коде)
1. `dotnet publish` + `Start-Aether.vbs` → видимое GUI-окно без консольного host
2. WebView2 Runtime при необходимости видео
3. Max + governor на реальной игре (priority apply/restore)
4. Regression script при желании полной уверенности

Без этих четырёх пунктов «пользовательская готовность» не подтверждена.  
С ними — техническая и функциональная базы совпадают.
