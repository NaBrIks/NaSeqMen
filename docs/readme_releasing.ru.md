# Релизы, сборка и CI (NaSeqMen)

[English](readme_releasing.md)

Этот документ фиксирует единый порядок версионирования, локальной сборки дистрибутивов, автоматических проверок (CI) и публикации релизов NaSeqMen на GitHub.

---

## 1. Модель веток и триггер релиза

**Базовая модель (принятая для NaSeqMen):** одна рабочая ветка `main` + релизы по Git-тегам вида `vX.Y.Z` (например, `v0.1.0`), по образцу `SeMaps`.

- Обычные коммиты и `push` в `main` запускают только **`ci.yml`** (сборка + автотесты + проверка JS) и **не публикуют** релиз.
- Публикация релиза запускается только при явном пуше тега **`v*`** (или ручном запуске `workflow_dispatch` в Actions) через **`release.yml`**.
- **CI ничего не придумывает сам** (принцип из `SPLA`): номер версии, запись в `CHANGELOG.md` и состав сборки готовятся локально в коммите до постановки тега; CI лишь жёстко проверяет совпадение и собирает артефакты.

> *Альтернатива (`work` → PR squash → `main`, как в `SPLA`):* имеет смысл, только если потребуется держать `main` строго «замороженной витриной последнего релиза». Пока над проектом работает один владелец, одноветочная схема с тегами `v*` избавляет от лишних PR и конфликтов обратного слияния `origin/main` в `work`. При необходимости переключить триггер на `work`/`main` можно позже без изменения скрипта сборки.

---

## 2. Единый источник версии и `CHANGELOG.md`

- **Версия продукта** задаётся вручную в корневом [Directory.Build.props](../Directory.Build.props):
  - `<VersionMajor>`, `<VersionMinor>`, `<VersionPatch>` (например, `0.1.0`);
  - из них формируются `<Version>`, `<AssemblyVersion>`, `<FileVersion>`, `<InformationalVersion>` — все бинарники (хост, ядро, плагины) и установщик получают один и тот же номер.
- **История изменений** ведётся в едином корневом `CHANGELOG.md` с заголовками разделов вида `## 0.1.0`.
- **Жёсткая проверка в `release.yml` (gate до публикации):**
  1. Имя тега `vX.Y.Z` (без `v`) **обязательно совпадает** с версией в `Directory.Build.props`.
  2. В `CHANGELOG.md` **обязательно существует** непустой раздел `## X.Y.Z`.
  3. Тело GitHub Release берётся дословно из этого раздела (`generate_release_notes: false`).
  4. Если любая проверка не пройдена — workflow завершается ошибкой, ничего не публикуя.

---

## 3. Форматы поставки (Self-Contained, без установки .NET Runtime)

Целевая платформа релизов: **Windows 10 / 11 (x64)**. Рантайм `.NET 11` (включая ASP.NET Core и Windows Desktop) вшивается внутрь сборки (`SelfContained=true`, `RuntimeIdentifier=win-x64`), поэтому пользователю **не нужно** ставить `.NET 11 SDK/Runtime`.

### Обязательные ограничения публикации
- **`PublishTrimmed=false`** и **`PublishSingleFile=false`** для `NaSeqMen.Host`:
  1. Узел `C# Function` (Roslyn `Microsoft.CodeAnalysis.CSharp.Scripting`) компилирует пользовательские скрипты против реальных сборок-референсов на диске.
  2. `PluginLoader` динамически загружает внешние плагины из `plugins\<PluginName>\` в изолированные `AssemblyLoadContext` с общим `NaSeqMen.Core.dll`.
- Отладочные символы `*.pdb` и XML-документация `*.xml` удаляются из релизного дерева (`DebugType=none`).
- Внешние плагины (`NaSeqMen.Nodes.Interception`, `NaSeqMen.Nodes.Obs`, `NaSeqMen.Nodes.Windows`) публикуются каждый в свою подпапку `plugins\<PluginName>\` **без дублирования** `NaSeqMen.Core.dll` и файлов рантайма.
- `interception.dll` и драйвер `oblitum/Interception` **никогда не включаются** в архив или установщик (см. [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)).

### Итоговые артефакты релиза `vX.Y.Z`

| Артефакт | Назначение | Где хранит `workspace.json` |
| --- | --- | --- |
| `NaSeqMen-vX.Y.Z-win-x64-portable.zip` | Распаковал и запустил без прав администратора; содержит файл-маркер `portable.mode` | Рядом с `NaSeqMen.Host.exe` (`workspace.json`) |
| `NaSeqMen-vX.Y.Z-win-x64-setup.exe` | Установщик **Inno Setup 6** (EN + RU, иконка `app.ico`, установка по умолчанию в `%LOCALAPPDATA%\Programs\NaSeqMen` без обязательного UAC, закрытие запущенного `NaSeqMen.Host.exe` при обновлении, опциональная *выключенная по умолчанию* галочка автозапуска, чистое удаление) | `%APPDATA%\NaSeqMen\workspace.json` |
| `SHA256SUMS.txt` | Контрольные суммы SHA-256 всех файлов релиза | — |

### Поведение при запуске (Portable vs Installed vs Dev)
1. **Хранение конфигурации (`workspace.json`):**
   - Если запущено из исходников репозитория (`local/` существует рядом с `src/`) → `local/workspace-v2.json`.
   - Иначе, если рядом с `NaSeqMen.Host.exe` лежит маркер `portable.mode` → `<AppDir>\workspace.json`.
   - Иначе (установленная версия) → `%APPDATA%\NaSeqMen\workspace.json` (дополнительно поддерживаются `%APPDATA%\NaSeqMen\plugins\` и `%APPDATA%\NaSeqMen\locales-override\`).
2. **Открытие редактора:**
   - При обычном запуске `NaSeqMen.Host.exe` двойным кликом автоматически открывает `http://127.0.0.1:17980` в браузере по умолчанию.
   - Ключ `--no-browser` отключает авто-открытие браузера (используется для тихого старта в системный трей / опционального автозапуска).
   - Ключ `--no-tray` отключает иконку трея (для headless / CI smoke-проверок).

---

## 4. Единый скрипт сборки и GitHub Actions

Локальная сборка и CI используют **один и тот же** скрипт, чтобы локально проверенный артефакт совпадал с тем, что уходит в GitHub Releases:

- **`scripts/Publish-Release.ps1`** (и обёртка `scripts/Publish-Release.cmd`):
  1. Останавливает запущенные процессы `NaSeqMen.Host.exe` из целевой папки публикации (не трогая чужие процессы).
  2. Читает версию из `Directory.Build.props` (или принимает `-Version`).
  3. Выполняет чистую `Release`-публикацию self-contained `win-x64` хоста и 3 внешних плагинов в `.publish\stage\`.
  4. Копирует `wwwroot/`, `locales/`, `LICENSE`, `THIRD_PARTY_NOTICES.md`, `README.md`, `README.ru.md`; чистит `*.pdb`, `*.xml`.
  5. Собирает **Portable ZIP** (с файлом `portable.mode` внутри).
  6. Находит компилятор Inno Setup 6 (`ISCC.exe` из `PATH`, `%LOCALAPPDATA%\Programs\Inno Setup 6` или `Program Files (x86)\Inno Setup 6`) и компилирует `installer/NaSeqMen.iss` → **Setup EXE** (без `portable.mode`).
  7. Формирует `SHA256SUMS.txt` в `.publish\release\`.

- **`.github/workflows/ci.yml`** (`windows-latest`, `.NET 11.0.x`):
  - Срабатывает на `push` в `main` и `pull_request`.
  - Выполняет `dotnet restore`, `dotnet build src/NaSeqMen.slnx -c Release`, запуск всех автотестов `src/NaSeqMen.Tests` и проверку синтаксиса фронтенда (`node --check`).

- **`.github/workflows/release.yml`** (`windows-latest`, `.NET 11.0.x`):
  - Срабатывает на `push` тега `v*` и `workflow_dispatch`.
  - Проверяет совпадение тега, `Directory.Build.props` и раздела в `CHANGELOG.md`.
  - Прогоняет те же сборки и автотесты, что `ci.yml`.
  - Запускает `scripts/Publish-Release.ps1` и проверяет, что собраны и `portable.zip`, и `setup.exe`, и `SHA256SUMS.txt`.
  - Выполняет smoke-тест опубликованного self-contained хоста (`--no-tray --no-browser`): проверяет `/api/plugins`, `/api/catalog?lang=ru`, `/api/docs/interception.hub?lang=ru`.
  - Публикует GitHub Release через `softprops/action-gh-release` с телом из `CHANGELOG.md` (`generate_release_notes: false`).

---

## 5. Пошаговый чеклист выпуска нового релиза

> Агент **не создаёт коммиты, теги и релизы** без явного поручения владельца.

1. Убедиться, что рабочая копия чистая, все автотесты (`dotnet run --project src/NaSeqMen.Tests`) зелёные, а в `src/`, `README*.md` и `installer/` нет личных путей и секретов.
2. Обновить версию в `Directory.Build.props` (например, `0.1.0`).
3. Написать раздел `## 0.1.0` в `CHANGELOG.md`.
4. Прогнать локально `scripts/Publish-Release.ps1` и проверить:
   - распакованный `NaSeqMen-v0.1.0-win-x64-portable.zip` запускается, грузит все 3 внешних плагина, открывает справку `?` на EN/RU и выполняет узел `C# Function`;
   - `NaSeqMen-v0.1.0-win-x64-setup.exe` корректно ставится, создаёт ярлыки с иконкой «Неоновая N-кривая», сохраняет `workspace.json` в `%APPDATA%\NaSeqMen` и чисто удаляется.
5. Закоммитить изменения релиза и запушить в `main`.
6. После подтверждения владельца поставить и запушить тег:
   ```powershell
   git tag v0.1.0
   git push origin v0.1.0
   ```
7. Дождаться зелёного прогона `Release` в GitHub Actions и проверить опубликованные артефакты на странице Releases.
