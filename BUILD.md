# Сборка и запуск Aether

## Требования

- Windows 10 (сборка 19041+) или Windows 11, **x64**
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) с поддержкой **Windows Desktop / WPF**
- Для видеоплеера: [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)

## Быстрый старт из исходников

1. Распакуйте архив полностью в отдельную папку.
2. Дважды щёлкните `Start-Aether.vbs`  
   (скрытый запуск: при первом старте соберёт self-contained Release и откроет окно).
3. Либо установка для текущего пользователя:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-Aether.ps1
```

## Ручная сборка

```powershell
dotnet restore .\src\Aether\Aether.csproj
dotnet publish .\src\Aether\Aether.csproj -c Release -r win-x64 --self-contained true -o .\artifacts\publish\Aether
.\artifacts\publish\Aether\Aether.exe
```

## Если `dotnet publish failed with exit code 1`

1. Убедитесь, что установлен именно **SDK 8**, а не только Runtime:
   ```powershell
   dotnet --list-sdks
   ```
   Должна быть строка вида `8.0.xxx`.
2. Откройте журнал:
   `%LOCALAPPDATA%\Aether\logs\launcher.log`
3. Частые причины:
   - нет .NET 8 SDK / Windows Desktop workload
   - неполная распаковка репозитория
   - антивирус блокирует запись в `artifacts\publish`
   - нет доступа к nuget.org (restore)

## Solution и тесты

```powershell
dotnet build .\Aether.sln -c Release
```

Тесты рассчитаны на Windows; на Linux/macOS WPF-проект не собирается.
