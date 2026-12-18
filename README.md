[![Обложка](./assets/cover.png?v=2)](https://github.com/Lisson87/revit-draft-mcp)

[English](README_en.md) | **Русский**

# revit-draft-mcp

MCP-сервер для Autodesk Revit: ИИ-клиент (Claude, Cline, MultiTool и другие) читает модель, чертит стены и проёмы, создаёт помещения и перекрытия, собирает данные. Состоит из трёх частей: сервер на TypeScript, надстройка Revit на C# и набор команд через Revit API.

> revit-draft-mcp: пакетное черчение, профили инструментов и оптимизация расхода токенов для Revit MCP-сервера. Основан на [mcp-servers-for-revit](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit) (история сохранена).

## Что изменено в этом форке

- **Компактный вывод.** Ответы инструментов — однострочный JSON без пустых полей, `uniqueId` и дублей `ElementId`; вложенный JSON разворачивается, большие ответы обрезаются с пометкой.
- **Профили инструментов.** `REVIT_MCP_PROFILE` (`read`, `core`, `draw`, `full`) сокращает схемы в каждом запросе: `core` — около 39 тыс. символов (`full` — около 59,5 тыс.).
- **Пакетное черчение.** `create_walls_batch`, `place_openings_batch` и `draw_level` принимают массивы, ссылаются на стены по индексу и работают за один вызов вместо цепочки «создать → узнать id → вставить».
- **`draw_level`.** Этаж целиком: уровни → стены → проёмы → перекрытия → помещения. Одна группа транзакций — один шаг Undo, ошибки по фазам и индексам.
- **`dryRun`.** Проверка уровней, типов, геометрии проёмов, площади перекрытий и контура помещений без изменений в модели.
- **Идемпотентность.** Необязательный `ref` пишется в Comments/Mark; повторный запуск пропускает уже созданные элементы (`skipped`). Добавлено для create_room, create_level, create_text_note, create_filled_region, create_surface_based_element (раньше — только create_walls_batch/place_openings_batch/draw_level). Поля ответа: skipped, skippedRooms, skippedNotes, skippedSurface и т.п.
- **Файлы вместо чата.** `export_room_data`, `get_material_quantities` и `analyze_model_statistics` пишут JSON в `%TEMP%\revit-mcp` и возвращают путь и сводку; полный массив — по `inline: true`.
- **Кэш модели.** `model_survey` хранится в `revit-data.db` по документу: `cached: true` при неизменном файле, `refresh`, `filter`, `limit` и `since` для дельты.
- **Параметры и выдача.** `get_element_parameters` и `set_element_parameters` (с `dryRun`), `get_warnings`, листы и видовые экраны, `batch_export` в PDF/DWG/DXF.
- **Проекция полей.** `get_current_view_elements`, `get_selected_elements`, `get_linked_elements`, `ai_element_filter` принимают `fields: string[]` (например "name,mark,category") — в выдаче остаются только названные ключи элементов, лишние поля (категория, параметры) не тратят токены.
- **Аудит и документация.** `get_project_info`, `check_model_health`, `find_untagged_elements`, `find_undimensioned_elements`, спецификации (`create_schedule`, `export_schedule`), виды и кроп (`create_view`, `set_view_crop`), семейства (`load_family`).
- **Координация и интерьеры.** Связи (`get_linked_elements`, `manage_links`), слоистые конструкции (`get_compound_structure`, `set_compound_structure`), worksets, сохранённые выборки, навигация, текст и заливки, графические переопределения, разрезы и elevations по помещениям (`create_views_from_rooms`).
- **Скорость.** Кэш компиляции Roslyn, одно постоянное TCP-соединение, одна транзакция и один `Regenerate()` на партию, общий таймаут команд.

## Требования

- **Node.js 20+** — для MCP-сервера.
- **Autodesk Revit 2020–2026** — любая поддерживаемая версия.
- **.NET SDK 8** и Visual Studio (или MSBuild) — только для сборки плагина и набора команд.

## Установка

### 1. Плагин Revit и набор команд

```powershell
dotnet build plugin/RevitMCPPlugin.csproj -c "Release R26"
dotnet build commandset/RevitMCPCommandSet.csproj -c "Release R26"
```

Скопируйте в папку надстроек Revit:

```
%APPDATA%\Autodesk\Revit\Addins\2026\
├── mcp-servers-for-revit.addin
└── revit_mcp_plugin\
    ├── RevitMCPPlugin.dll
    ├── ... зависимости
    └── Commands\
        └── RevitMCPCommandSet\
            ├── command.json
            └── 2026\
                └── RevitMCPCommandSet.dll
```

Для Revit 2020–2024 используйте конфигурации `Release R20`–`Release R24` и папку `Addins\<год>`. Готовые архивы, если они собраны, лежат в разделе **Releases**.

### 2. MCP-сервер

```bash
cd server
npm install
npm run build
```

Подключите локальную сборку в конфигурации клиента (Claude Desktop, MultiTool, Cline):

```json
{
  "mcpServers": {
    "revit-draft-mcp": {
      "command": "node",
      "args": ["C:\\revit-draft-mcp\\server\\build\\index.js"],
      "env": { "REVIT_MCP_PROFILE": "core" }
    }
  }
}
```

Для Claude Code:

```bash
claude mcp add revit-draft-mcp -- node "C:\Projects\mcp-servers-for-revit\server\build\index.js"
```

Пакет под старым именем `npx mcp-server-for-revit` (npm) — оригинальный проект без изменений форка; сборка из этого репозитория собирается локально (см. ниже).

### 3. Revit

1. Запустите Revit и нажмите **«Всегда загружать»**, если появится предупреждение о неизвестной надстройке.
2. На вкладке **mcp-servers-for-revit** откройте **Settings**, включите нужные команды и нажмите **Save**.
3. Включите **Revit MCP Switch**.

## Конфигурация

Плагин слушает только `127.0.0.1` и требует токен. Плагин и сервер читают один файл:

```
%APPDATA%\revit_mcp_plugin\config.json
```

```json
{
  "port": 8080,
  "token": "<генерируется автоматически>",
  "timeoutSeconds": 300
}
```

- `timeoutSeconds` (5–3600, по умолчанию 300) — общий таймаут команд для плагина и сервера.
- Смена токена: удалите файл, сервер перечитает его при подключении.
- `send_code_to_revit` выполняет произвольный C# внутри Revit — не включайте его для недоверенных клиентов.

## Профили инструментов

| Профиль | Инструментов | Назначение |
| ------- | ------------ | ---------- |
| `read` | 20 | чтение и аудит модели |
| `lite` | 18 | минимальный набор для черчения: стены, проёмы, этаж, комнаты, аннотации |
| `core` (по умолчанию) | 36 | повседневное черчение |
| `draw` | 49 | `core` + сетки, размеры, каркас, марки |
| `full` | 59 | все инструменты |

Профиль задаётся переменной REVIT_MCP_PROFILE в блоке env/environment MCP-клиента, в окружении Windows или в файле %APPDATA%\revit_mcp_plugin\revit-mcp-profile.txt (его пишет set_profile). Можно перечислить инструменты явно: core,analyze_model_statistics. Инструменты вне профиля не регистрируются и не видны модели.

Переключение без перезапуска: MCP-инструмент set_profile (read, lite, core, draw, full или список через запятую; сохраняется для перезапусков) снимает регистрацию исключённых инструментов и добавляет новые, затем шлёт tools/list_changed. Revit и MCP-сервер не перезапускаются; клиенты, кэширующие список, перечитывают его по уведомлению (иначе — повторный tools/list). set_profile регистрируется во всех профилях.

## Инструменты

| Группа | Инструменты |
| ------ | ----------- |
| Чтение | `get_current_view_info`, `get_current_view_elements`, `get_selected_elements`, `get_available_family_types`, `model_survey`, `get_element_parameters`, `get_warnings`, `get_project_info`, `check_model_health`, `find_untagged_elements`, `find_undimensioned_elements` |
| Данные | `export_room_data`, `get_material_quantities`, `analyze_model_statistics`, `query_stored_data` |
| Черчение | `create_level`, `create_walls_batch`, `place_openings_batch`, `draw_level`, `create_room`, `create_line_based_element`, `create_point_based_element`, `create_surface_based_element`, `create_structural_framing_system`, `place_openings` |
| Аннотации | `create_grid`, `create_dimensions`, `tag_all_walls`, `tag_all_rooms`, `color_elements` |
| Правка и код | `delete_element`, `operate_element`, `set_element_parameters`, `send_code_to_revit` |
| Документация | `create_sheet`, `place_viewport`, `batch_export`, `create_schedule`, `export_schedule` |
| Виды и семейства | `create_view`, `set_view_crop`, `load_family` |
| Координация | `get_linked_elements`, `manage_links` |
| Слоистые конструкции | `get_compound_structure`, `set_compound_structure` |
| Worksets | `get_worksets`, `set_element_workset` |
| Выбор и навигация | `save_selection`, `load_selection`, `navigate_view` |
| Оформление | `create_text_note`, `create_filled_region`, `override_graphics`, `create_views_from_rooms` |
| Прочее | `ai_element_filter`, `store_project_data`, `store_room_data`, `say_hello` |

Крупные результаты (`export_room_data`, `get_material_quantities`, `analyze_model_statistics`) сохраняются в `%TEMP%\revit-mcp\<документ>-<вид>.json`; в ответе — `file`, размер и сводка. `model_survey` кэшируется в `%APPDATA%\revit_mcp_plugin\revit-data.db`.

## Архитектура

```mermaid
flowchart LR
    Client["MCP-клиент"] <-->|stdio| Server["MCP-сервер<br/><code>server/</code>"]
    Server <-->|TCP, JSON-RPC| Plugin["Плагин Revit<br/><code>plugin/</code>"]
    Plugin --> CommandSet["Набор команд<br/><code>commandset/</code>"]
    CommandSet --> Revit["Revit API"]
```

## Разработка

```bash
# сервер
cd server
npm install
npm run build

# плагин и команды
dotnet build mcp-servers-for-revit.sln -c "Release R26"
```

Сборка решения раскладывает готовый комплект в `plugin/bin/AddIn 2026 Release R26/`.

Тесты — интеграционные, против запущенного Revit:

```bash
dotnet test -c Debug.R26 -r win-x64 tests/commandset
```

## Структура проекта

```
mcp-servers-for-revit/
├── command.json          # манифест набора команд
├── server/               # MCP-сервер (TypeScript)
├── plugin/               # надстройка Revit (C#)
├── commandset/           # команды Revit API (C#)
├── tests/                # интеграционные тесты
└── assets/               # изображения документации
```

## Благодарности и лицензия

Форк проекта [mcp-servers-for-revit](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit); оригиналы: [revit-mcp](https://github.com/mcp-servers-for-revit/revit-mcp), [revit-mcp-plugin](https://github.com/mcp-servers-for-revit/revit-mcp-plugin), [revit-mcp-commandset](https://github.com/mcp-servers-for-revit/revit-mcp-commandset).

Лицензия — [MIT](LICENSE).
