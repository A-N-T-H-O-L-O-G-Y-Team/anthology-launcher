# Тесты лаунчера и MO2

Для проверки в Windows нужны [.NET SDK](../global.json) и Lua 5.1. Обе команды выполняются в корне репозитория.

```powershell
dotnet test .\tests\Anthology.Mo2.Core.Tests\Anthology.Mo2.Core.Tests.csproj -c Release
lua .\tests\lua\session_commands_test.lua .\src\Anthology.Mo2.Core\Resources\zz_anthology_launcher_preset_commands.script
```

| Что изменили | Какие тесты смотреть |
| --- | --- |
| Выбор папки внутри ZIP, 7z, установка нескольких вариантов | [ManualArchiveInstallerTests](Anthology.Mo2.Core.Tests/ManualArchiveInstallerTests.cs) |
| Выбор компонентов FOMOD | [FomodInstallerTests](Anthology.Mo2.Core.Tests/FomodInstallerTests.cs) |
| Профили, приоритеты и конфликты | [Mo2ProfileManagerTests](Anthology.Mo2.Core.Tests/Mo2ProfileManagerTests.cs) · [Mo2EditingAndPresetCompatibilityTests](Anthology.Mo2.Core.Tests/Mo2EditingAndPresetCompatibilityTests.cs) |
| Чтение архивов игры | [XRayDatabaseReaderTests](Anthology.Mo2.Core.Tests/XRayDatabaseReaderTests.cs) |
| Параметры запуска и команды | [GameSessionCommandsTests](Anthology.Mo2.Core.Tests/GameSessionCommandsTests.cs) · [проверка в Lua](lua/session_commands_test.lua) |

Проверки работают с тестовыми данными. Для отдельного набора добавьте к первой команде, например, `--filter FullyQualifiedName~FomodInstallerTests`. Проверку поведения самого мода в игре проводите в отдельном профиле.
