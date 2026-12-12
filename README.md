[![Обложка](./assets/cover.png?v=2)](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit)

[English](README_en.md) | **Русский**

# mcp-servers-for-revit

**Подключение ИИ-ассистентов к Autodesk Revit через Model Context Protocol.**

mcp-servers-for-revit позволяет ИИ-клиентам — Claude, Cline и другим MCP-совместимым инструментам — читать, создавать, изменять и удалять элементы в проектах Revit. Проект состоит из трёх компонентов: MCP-сервера на TypeScript, который предоставляет инструменты ИИ; надстройки Revit на C#, которая передаёт команды в Revit; и набора команд, реализующего сами операции через Revit API.

> [!NOTE]
> Это форк оригинального проекта [revit-mcp](https://github.com/mcp-servers-for-revit/revit-mcp) с дополнительными инструментами и улучшениями.

## Архитектура

```mermaid
flowchart LR
    Client["MCP-клиент<br/>(Claude, Cline и др.)"]
    Server["MCP-сервер<br/><code>server/</code>"]
    Plugin["Плагин Revit<br/><code>plugin/</code>"]
    CommandSet["Набор команд<br/><code>commandset/</code>"]
    Revit["Revit API"]

    Client <-->|stdio| Server
    Server <-->|WebSocket| Plugin
    Plugin -->|загружает| CommandSet
    CommandSet -->|выполняет| Revit
```

**MCP-сервер** (TypeScript) преобразует вызовы инструментов от ИИ-клиентов в сообщения WebSocket. **Плагин Revit** (C#) работает внутри Revit, принимает эти сообщения и передаёт их **набору команд** (C#), который выполняет операции через Revit API и возвращает результат обратно по цепочке.

## Требования

- **Node.js 20+** (для MCP-сервера)
- **Autodesk Revit 2020–2026** (любая поддерживаемая версия)

## Быстрый старт (готовый релиз)

1. Скачайте ZIP для вашей версии Revit со страницы [Releases](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit/releases) (например, `mcp-servers-for-revit-v1.0.0-Revit2025.zip`).

2. Распакуйте архив и скопируйте содержимое в папку надстроек Revit:
   ```
   %AppData%\Autodesk\Revit\Addins\<версия Revit>\
   ```
   После копирования должно получиться:
   ```
   Addins/2025/
   ├── mcp-servers-for-revit.addin
   └── revit_mcp_plugin/
       ├── RevitMCPPlugin.dll
       ├── ...
       └── Commands/
           └── RevitMCPCommandSet/
               ├── command.json
               └── 2025/
                   ├── RevitMCPCommandSet.dll
                   └── ...
   ```

3. Настройте MCP-сервер в вашем ИИ-клиенте (см. раздел [Настройка MCP-сервера](#настройка-mcp-сервера)).

4. Запустите Revit. Если появится предупреждение о неизвестной надстройке, нажмите **«Всегда загружать»** (Always Load).

5. В Revit нажмите кнопку **Settings** на вкладке mcp-servers-for-revit, включите нужные команды и нажмите **Save**.

## Настройка MCP-сервера

MCP-сервер опубликован как npm-пакет и может запускаться напрямую через `npx`.

**Claude Code**

Выполните команду в **терминале** (не внутри Claude Code):

```bash
claude mcp add mcp-server-for-revit -- cmd /c npx -y mcp-server-for-revit
```

**Claude Desktop**

Claude Desktop → Settings → Developer → Edit Config → `claude_desktop_config.json`:

```json
{
    "mcpServers": {
        "mcp-server-for-revit": {
            "command": "cmd",
            "args": ["/c", "npx", "-y", "mcp-server-for-revit"]
        }
    }
}
```

Перезапустите Claude Desktop. Если появился значок молотка, MCP-сервер подключён.

### Безопасность и конфигурация

Плагин слушает только `127.0.0.1` и требует токен доступа. Плагин и MCP-сервер читают один и тот же пользовательский файл:

```
%APPDATA%\revit_mcp_plugin\config.json
```

```json
{
  "port": 8080,
  "token": "<генерируется автоматически при первом запуске>",
  "timeoutSeconds": 300
}
```

Токен создаётся при инициализации плагина. Чтобы сменить токен, удалите файл — сервер перечитывает его при каждом подключении. Если порт 8080 уже занят, измените `port` в этом файле и перезапустите Revit и MCP-клиент. `timeoutSeconds` (по умолчанию 300, допустимо 5–3600) — общий таймаут команд: его читают и плагин, и сервер, поэтому стороны сдаются одновременно.

`send_code_to_revit` компилирует и выполняет произвольный C#-код внутри процесса Revit. Не включайте его, если подключённому клиенту нет полного доверия.

### Профили инструментов

Описания инструментов уходят модели в каждом запросе, поэтому набор можно ограничить переменной окружения `REVIT_MCP_PROFILE`:

| Профиль | Инструментов | Назначение |
| ------- | ------------ | ---------- |
| `read` | 9 | только чтение и аудит модели |
| `core` (по умолчанию) | 17 | повседневное черчение |
| `draw` | 23 | `core` + сетки, размеры, каркас, марки |
| `full` | 31 | все инструменты |

Можно перечислить инструменты явно: `REVIT_MCP_PROFILE=core,analyze_model_statistics` — профили и отдельные имена складываются. Неизвестное значение приводит к `core` и предупреждению в stderr.

Переменная задаётся в конфигурации MCP-клиента, в блоке окружения локального сервера (`environment`), либо в окружении пользователя Windows.

Большие ответы (`export_room_data`, `get_material_quantities`, `analyze_model_statistics`) пишутся в `%TEMP%\revit-mcp\<документ>-<вид>.json`, в ответе — путь и сводка; `inline: true` дополнительно возвращает данные в чат.

`model_survey` кэшируется в `revit-data.db` по документу: повторный вызов при неизменном файле отдаёт `cached: true`; `refresh: true` — пересканировать, `filter` и `limit` — сузить списки, `since` — только изменения с указанного времени.

`draw_level` выполняет этаж одной группой транзакций (один шаг Undo): уровни → стены → проёмы → перекрытия → помещения. `dryRun: true` проверяет уровни, типы, геометрию проёмов и контур помещений; `ref` на элементе делает повторный запуск идемпотентным.

![Подключение Claude Desktop](./assets/claude.png)

## Установка плагина Revit вручную

В релизном ZIP плагин уже включён. Для ручной установки:

1. Соберите плагин из `plugin/` (см. раздел [Разработка](#разработка)).
2. Скопируйте `mcp-servers-for-revit.addin` в `%AppData%\Autodesk\Revit\Addins\<версия>\`.
3. Скопируйте папку `revit_mcp_plugin/` в ту же папку надстроек.

## Установка набора команд вручную

В релизном ZIP набор команд уже установлен внутри плагина. Для ручной установки:

1. Соберите набор команд из `commandset/` (см. раздел [Разработка](#разработка)).
2. В папке установки плагина создайте `Commands/RevitMCPCommandSet/<год>/`.
3. Скопируйте собранные DLL в эту папку.
4. Скопируйте `command.json` (из корня репозитория) в `Commands/RevitMCPCommandSet/`.

## Поддерживаемые инструменты

Инструменты вне активного профиля не регистрируются и не видны клиенту.

| Инструмент | Описание |
| ---------- | -------- |
| `get_current_view_info` | Информация о текущем активном виде |
| `get_current_view_elements` | Элементы текущего активного вида |
| `get_available_family_types` | Доступные типы семейств в текущем проекте |
| `get_selected_elements` | Текущий выбранный элемент |
| `get_material_quantities` | Объёмы материалов в JSON-файл со сводкой |
| `ai_element_filter` | Интеллектуальный поиск элементов для ИИ-ассистентов |
| `analyze_model_statistics` | Статистика модели в JSON-файл со сводкой |
| `create_point_based_element` | Создание точечных элементов (двери, окна, мебель) |
| `create_line_based_element` | Создание линейных элементов (стены, балки, трубы) |
| `create_walls_batch` | Пакетное создание стен по отрезкам |
| `draw_level` | Этаж одним вызовом: уровни, стены, проёмы, перекрытия, помещения |
| `place_openings_batch` | Двери и окна по индексу стены |
| `create_surface_based_element` | Создание поверхностных элементов (перекрытия, потолки, крыши) |
| `create_grid` | Создание сетки с автоматическим шагом |
| `create_level` | Создание уровней на заданных отметках |
| `create_room` | Создание и размещение помещений |
| `create_dimensions` | Создание размеров на текущем виде |
| `create_structural_framing_system` | Создание системы несущих балок |
| `delete_element` | Удаление элементов по ID |
| `operate_element` | Операции с элементами (выбор, цвет, скрытие и т.д.) |
| `color_elements` | Раскраска элементов по значению параметра |
| `tag_all_walls` | Маркировка всех стен на текущем виде |
| `tag_all_rooms` | Маркировка всех помещений на текущем виде |
| `export_room_data` | Помещения в JSON-файл со сводкой |
| `store_project_data` | Сохранение метаданных проекта в локальную базу |
| `store_room_data` | Сохранение метаданных помещений в локальную базу |
| `query_stored_data` | Запрос сохранённых данных проекта и помещений |
| `send_code_to_revit` | Отправка C#-кода в Revit на выполнение |
| `say_hello` | Приветственный диалог в Revit (проверка подключения) |

## Тестирование

Тестовый проект использует [Nice3point.TUnit.Revit](https://github.com/Nice3point/RevitUnit) для интеграционных тестов против запущенного экземпляра Revit. Отдельно устанавливать надстройку не нужно — фреймворк сам внедряется в работающий процесс Revit.

### Предварительные требования

- **.NET 10 SDK** — требуется для Nice3point.Revit.Sdk 6.1.0. Установка: `winget install Microsoft.DotNet.SDK.10`
- **Autodesk Revit 2026** (или 2025) — должен быть установлен и лицензирован на машине

### Запуск тестов

1. Откройте Revit 2026 (или 2025) и дождитесь полной загрузки.
2. Запустите тесты из командной строки:

```bash
# Для Revit 2026
dotnet test -c Debug.R26 -r win-x64 tests/commandset

# Для Revit 2025
dotnet test -c Debug.R25 -r win-x64 tests/commandset
```

> **Примечание:** флаг `-r win-x64` обязателен на ARM64-машинах, так как сборки Revit API существуют только для x64.

Либо можно использовать `dotnet run`:

```bash
cd tests/commandset
dotnet run -c Debug.R26
```

### Поддержка IDE

- **JetBrains Rider** — включите «Testing Platform support» в Settings > Build, Execution, Deployment > Unit Testing > Testing Platform.
- **Visual Studio** — тесты должны отображаться в стандартном Test Explorer.

### Структура тестов

| Каталог | Назначение |
|---------|------------|
| `tests/commandset/AssemblyInfo.cs` | Глобальная регистрация `[assembly: TestExecutor<RevitThreadExecutor>]` |
| `tests/commandset/Architecture/` | Тесты команд создания уровней и помещений |
| `tests/commandset/DataExtraction/` | Тесты статистики модели, экспорта помещений и объёмов материалов |
| `tests/commandset/ColorSplashTests.cs` | Тесты переопределения цвета |
| `tests/commandset/TagRoomsTests.cs` | Тесты маркировки помещений |

### Как писать новые тесты

Тестовые классы наследуются от `RevitApiTest` и используют асинхронные проверки TUnit:

```csharp
public class MyTests : RevitApiTest
{
    private static Document _doc;

    [Before(HookType.Class)]
    [HookExecutor<RevitThreadExecutor>]
    public static void Setup()
    {
        _doc = Application.NewProjectDocument(UnitSystem.Imperial);
    }

    [After(HookType.Class)]
    [HookExecutor<RevitThreadExecutor>]
    public static void Cleanup()
    {
        _doc?.Close(false);
    }

    [Test]
    public async Task MyTest_Condition_ExpectedResult()
    {
        var elements = new FilteredElementCollector(_doc)
            .WhereElementIsNotElementType()
            .ToElements();

        await Assert.That(elements.Count).IsGreaterThan(0);
    }
}
```

## Разработка

### MCP-сервер

```bash
cd server
npm install
npm run build
```

Сервер компилирует TypeScript в `server/build/`. Во время разработки его можно запускать напрямую: `npx tsx server/src/index.ts`.

### Плагин Revit и набор команд

Откройте `mcp-servers-for-revit.sln` в Visual Studio. Решение содержит проекты плагина и набора команд. Конфигурации сборки охватывают Revit 2020–2026:

- **Revit 2020–2024**: .NET Framework 4.8 (`Release R20` … `Release R24`)
- **Revit 2025–2026**: .NET 8 (`Release R25`, `Release R26`)

При сборке решения автоматически собирается готовый к установке комплект в `plugin/bin/AddIn <год> <конфигурация>/` — набор команд копируется в папку `Commands/` плагина.

## Структура проекта

```
mcp-servers-for-revit/
├── mcp-servers-for-revit.sln    # Общее решение (плагин + набор команд + тесты)
├── command.json                 # Манифест набора команд
├── server/                      # MCP-сервер (TypeScript) — инструменты для ИИ
├── plugin/                      # Надстройка Revit (C#) — мост внутри Revit
├── commandset/                  # Реализация команд (C#) — операции Revit API
├── tests/                       # Интеграционные тесты (C#) — TUnit против живого Revit
├── assets/                      # Изображения для документации
├── .github/                     # CI/CD, руководство для контрибьюторов, кодекс поведения
├── LICENSE
├── README.md
└── README_en.md
```

## Релиз

Все релизы запускаются одним тегом `v*`. [Workflow релиза](.github/workflows/release.yml) автоматически:

- собирает плагин Revit и набор команд для Revit 2020–2026;
- создаёт GitHub-релиз с архивами `mcp-servers-for-revit-vX.Y.Z-Revit<год>.zip`;
- публикует MCP-сервер в npm как [`mcp-server-for-revit`](https://www.npmjs.com/package/mcp-server-for-revit).

Чтобы выпустить релиз:

1. Запустите скрипт обновления версии (обновляет `server/package.json`, `server/package-lock.json` и `plugin/Properties/AssemblyInfo.cs`, затем делает коммит и тег):
   ```powershell
   ./scripts/release.ps1 -Version X.Y.Z
   ```

2. Отправьте изменения, чтобы запустить workflow:
   ```bash
   git push origin main --tags
   ```

> [!NOTE]
> Публикация в npm использует [trusted publishing](https://docs.npmjs.com/trusted-publishers/) через OIDC — npm-токен не требуется. Provenance-аттестация создаётся автоматически.

## Благодарности

Этот проект — форк работы команды [mcp-servers-for-revit](https://github.com/mcp-servers-for-revit). Оригинальные репозитории:

- [revit-mcp](https://github.com/mcp-servers-for-revit/revit-mcp) — MCP-сервер
- [revit-mcp-plugin](https://github.com/mcp-servers-for-revit/revit-mcp-plugin) — плагин Revit
- [revit-mcp-commandset](https://github.com/mcp-servers-for-revit/revit-mcp-commandset) — набор команд

Спасибо авторам оригинала за основу, на которой построен этот проект.

## Лицензия

[MIT](LICENSE)
