# Stage 3.24.1 — исправление System.IO в WPF и защита CSV-экспорта

## Исправление ошибок сборки

В `VideoMiniPlayerWindow.xaml.cs` и `GamePerformanceReportService.cs` добавлен явный `using System.IO;`. Оба файла используют `Path`, `Directory`, `File`, потоки и файловые режимы. Хотя в основном SDK-проекте включены implicit usings, временный WPF markup-compilation проект может иметь иной набор generated global usings. Явный импорт делает зависимость источника очевидной и устраняет ошибки CS0103/CS0246 из журнала сборки.

## Дополнительная проверка экспорта

Портативный набор `Aether.PerformanceReports.Tests` дополнен проверкой отказа экспорта при отсутствии завершённых игровых сессий. Проверяется, что существующий CSV не изменяется и временный файл не создаётся. Ожидаемое число проверочных утверждений увеличено с 17 до 20.

## Проверка на Windows

После установки выполните из корня проекта:

```powershell
dotnet restore .\src\Aether\Aether.csproj
dotnet build .\src\Aether\Aether.csproj -c Release --no-restore
dotnet run --project .\tests\Aether.PerformanceReports.Tests\Aether.PerformanceReports.Tests.csproj -c Release
```

В подготовительной среде Linux нет .NET SDK/MSBuild и WPF toolchain, поэтому фактическая Windows-сборка здесь не заявляется. Статические проверки подтверждают явные импорты, структуру кода, тестовые сценарии и целостность пакета, но не заменяют компиляцию C#.
