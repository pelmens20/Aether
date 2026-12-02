# Установка, обновление и выпуск Aether

## Готовая сборка

1. Откройте GitHub Releases репозитория и скачайте `Aether-win-x64.zip`.
2. Распакуйте архив в отдельную папку.
3. Запустите `Install-Aether.ps1` через PowerShell. Приложение установится в `%LOCALAPPDATA%\Programs\Aether`; будут созданы ярлыки рабочего стола и меню «Пуск».
4. Администраторские права не требуются. Для self-contained релиза .NET Desktop Runtime отдельно не нужен.

Если политика PowerShell блокирует скрипт, из папки распакованного архива выполните:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-Aether.ps1
```

Для встроенного видеоплеера может потребоваться Microsoft Edge WebView2 Runtime. Это отдельная зависимость, не входящая в .NET.

## Запуск без установки

Можно запустить `Aether.exe` из распакованной папки: это графический WPF `WinExe`, дополнительное окно cmd не создаётся. Не удаляйте папку, пока используете приложение. Пользовательские настройки в любом случае хранятся отдельно в `%LOCALAPPDATA%\Aether`.

Для запуска из полного исходного проекта без видимого PowerShell/cmd используйте `Start-Aether.vbs`: он вызывает скрытый launcher, собирает self-contained Release при первом запуске и затем открывает `Aether.exe`. Для чистого исходного клона также доступен интерактивный `Install-Aether.ps1`.

## Установка из исходников

Из корня клонированного репозитория установку можно выполнить командой:

```powershell
.\Install-Aether.ps1
```

Либо запустить `Start-Aether.vbs` для скрытой сборки/запуска без отдельного окна терминала (для сборки нужен .NET 8 SDK).

Требуется Windows x64. При отсутствии .NET 8 SDK скрипт предложит установить его через winget; без согласия пользователя ничего не устанавливается. После установки SDK иногда требуется открыть новое окно PowerShell и повторить команду.

## Обновление

Закройте Aether и запустите установщик из новой версии. Он подготавливает пакет во временном каталоге, заменяет приложение и создаёт ярлыки. `%LOCALAPPDATA%\Aether` не затрагивается.

## Удаление

Запустите `Uninstall-Aether.ps1` из распакованного релизного архива или исходного репозитория. По умолчанию удаляются только файлы приложения и ярлыки. Настройки, библиотека, журналы и пользовательские темы остаются в `%LOCALAPPDATA%\Aether`.

Удаление пользовательских данных требует явного флага и дополнительного подтверждения:

```powershell
.\Uninstall-Aether.ps1 -RemoveUserData
```

## Сборка вручную

```powershell
dotnet restore .\Aether.sln
dotnet build .\Aether.sln -c Release --no-restore
dotnet publish .\src\Aether\Aether.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o .\artifacts\publish\Aether
```

Скопируйте `Install-Aether.ps1` и `Uninstall-Aether.ps1` в publish-папку и упакуйте её содержимое в `Aether-win-x64.zip`.

## GitHub Releases

`.github/workflows/release.yml` запускается по тегу `v*` или вручную. Workflow выполняет статические проверки, сборку solution, portable handle-guard и Windows regression/scanner suites, публикует self-contained `win-x64` и формирует ZIP. При push тега создаётся GitHub Release.

## Приёмка перед выпуском

- Windows Release build и все regression suites завершились успешно.
- Архив устанавливается на чистом профиле без .NET Desktop Runtime.
- Ярлыки открывают правильную рабочую папку.
- Повторная установка поверх старой версии сохраняет пользовательские данные.
- Uninstall без `-RemoveUserData` не удаляет `%LOCALAPPDATA%\Aether`.
- WebView2 проверен отдельно; его наличие/отсутствие корректно отражается в release notes.
- Указаны все непроверенные runtime-сценарии.

CI и self-contained publish не заменяют ручную проверку WPF-интерфейса на Windows.
