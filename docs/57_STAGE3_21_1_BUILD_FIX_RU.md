# Stage 3.21.1 — исправление компиляции StartupRecoveryService

## Причина ошибки

В Windows Release/WPF-сборке Stage 3.21 компилятор не видел типы и методы пространства имён `System.IO` внутри `StartupRecoveryService.cs`:

- `Path`;
- `Directory`;
- `File`;
- `FileStream`;
- `FileMode`;
- `FileAccess`;
- `FileShare`.

Все девять сообщений `CS0103`/`CS0246` относились к одной причине: файл использовал API файловой системы, но не импортировал `System.IO` явно.

## Исправление

В `src/Aether/Services/StartupRecoveryService.cs` добавлен явный импорт:

```csharp
using System.IO;
```

Логика marker-файла, момент его создания/удаления и политика Safe Mode не менялись. Исправление не ослабляет восстановление и не отключает проверку ошибок.

Несмотря на `ImplicitUsings` в проекте, явный импорт оставлен намеренно: этот сервис непосредственно использует файловую систему, а явная зависимость делает исходник понятным и устойчивым к различиям в генерации global usings для WPF temporary projects.

## Проверки

- `Validate-Aether-Stage3211.py` подтверждает наличие импорта, проверяет манифест и компоновку C#.
- `Validate-Aether-Stage321.py` проверяет Stage 3.21 с учётом самого свежего переопределения файла в Stage 3.21.1.
- Накопительный `Validate-Aether-Static.py` запускает оба валидатора.
- Windows CI собирает WPF-проект командой:

```powershell
dotnet build .\src\Aether\Aether.csproj --configuration Release
```

Статическая проверка в Linux не является подтверждением успешной сборки WPF. До получения результата Windows CI корректный статус компиляции — **ожидает подтверждения**.
