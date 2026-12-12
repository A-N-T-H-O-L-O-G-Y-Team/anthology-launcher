![A.N.T.H.O.L.O.G.Y · Лаунчер](brand/cover.png)

[Команда](https://github.com/A-N-T-H-O-L-O-G-Y-Team)　/　[Мастерская](https://github.com/A-N-T-H-O-L-O-G-Y-Team/anthology-modding)　/　[Обсуждения](https://github.com/A-N-T-H-O-L-O-G-Y-Team/anthology-modding/discussions)　/　[Сообщить об ошибке](https://github.com/A-N-T-H-O-L-O-G-Y-Team/anthology-modding/issues/new?template=bug.yml)

# A.N.T.H.O.L.O.G.Y Launcher

Клиент для запуска сборки, управления профилями Mod Organizer 2 и установки аддонов. Снимок Windows-клиента `0.7.0-alpha.68`. Для проверки своего аддона начните с [шаблона](https://github.com/A-N-T-H-O-L-O-G-Y-Team/anthology-addon-template).

| Что найти | Исходный код |
| --- | --- |
| Главное окно и страницы | [Main.razor](src/Anthology.Launcher/Main.razor) · [стили](src/Anthology.Launcher/wwwroot/css) |
| Профили, разделители и приоритеты | [Mo2ProfileManager.cs](src/Anthology.Mo2.Core/Mo2ProfileManager.cs) |
| Установка архивов и FOMOD | [Установщик](src/Anthology.Mo2.Core/Mo2ArchiveInstaller.cs) · [разбор вариантов](src/Anthology.Mo2.Core/FomodEngine.cs) |
| Обновления | [Общие типы данных](src/Anthology.Contracts) · [клиент обновлений](src/Anthology.Update.Core) |
| Переписка с поддержкой | [Почтовый модуль](src/Anthology.SupportMail) |
| Другие пути запуска | [Linux](src/Anthology.Launcher.Linux) · [Proton](src/Anthology.Launcher.ProtonBootstrap) · [Windows](deploy/Integrated) |

[Запустить тесты MO2, установки FOMOD и команд Lua](tests/README.md)

## Локальная сборка

В Windows x64 установите .NET SDK по [global.json](global.json). Для отображения интерфейса нужен WebView2 Runtime. В PowerShell выполните

```powershell
git clone https://github.com/A-N-T-H-O-L-O-G-Y-Team/anthology-launcher.git
cd anthology-launcher
dotnet build .\src\Anthology.Launcher\Anthology.Launcher.csproj -c Release
```

При первом запуске используйте тестовые каталоги игры и MO2. Для отладки интерфейса достаточно Windows-проекта. Локальная сборка не публикует обновления. Публичный ключ в `TrustedKeys` служит для проверки подписей.

Для сообщения об ошибке укажите версию лаунчера, режим окна, масштаб Windows и действия до сбоя. Скройте адреса почты и имена каталогов на снимках экрана.
