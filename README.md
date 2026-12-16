# RevitIntelligentChat

ИИ-агент для Autodesk Revit в виде стыкуемой панели: видит активную модель, ищет и читает элементы, меняет параметры и создаёт виды, листы, таблицы и инженерные элементы. Каждое изменение показывается карточкой подтверждения и выполняется одной транзакцией Revit с проверкой результата.

Устройство повторяет [PilotIntelligentChat](https://github.com/PilotOpenTools/PilotIntelligentChat): общий чат берётся из `NetIntelligentChat.Sources` `0.1.10`, а слой Revit (инструменты, шлюз к Revit API, профиль и локализация) написан в этом репозитории. Поддерживается интеграция с базой знаний через MCP-расширения NetIntelligentChat (EzRag).

## Что умеет

- Стыкуемая панель справа в Revit (при ошибке регистрации — отдельное окно), кнопка **«Чат с ИИ»** (в англоязычном Revit — **Chat with AI**) на вкладке **RevitIntelligentChat**. Тема и язык чата по умолчанию следуют Revit.
- **112 инструментов** в 8 группах: чтение модели, изменение, оформление, семейства, анализ, инженерные сети, связи, документ и файлы. Полный каталог: [docs/tools.md](docs/tools.md).
- Режимы доступа из NetIntelligentChat: «Только чтение», «С подтверждением» (по умолчанию при первом запуске), «Без подтверждений» (включается пользователем в настройках). Удаление, очистка, открытие/сохранение/закрытие, синхронизация и экспорт подтверждаются всегда.
- Большие выборки возвращаются наборами `sN`: модель работает с ними через `set_view`, `set_transform`, `set_export`, не загружая тысячи строк в контекст.
- Выделение элементов в окне Revit, временная изоляция, разбор графики вида (переопределения категорий/элементов/фильтров и проверка прохождения фильтра), копирование фильтров между видами, слои многослойных конструкций и создание внутренних видов-разрезов помещений (North/West/South/East).
- Все операции с Revit API выполняются на UI-потоке Revit через `ExternalEvent`.
- База знаний EzRag подключается в настройках чата: **Settings → Extensions → Add a knowledge base…** (адрес `localhost:8765` и ключ со вкладки Connect сервера EzRag).
- Многоязычная сборка под Revit 2020–2027 из одного проекта.

## Структура репозитория

| Путь | Назначение |
|---|---|
| `src/RevitIntelligentChat.Core` | Ядро без Revit API: описание 112 инструментов, схемы, группы, профиль, системный промпт, русская локализация, контракт `IRevitGateway` |
| `src/RevitIntelligentChat.Plugin` | Надстройка Revit: точка входа, лента, панель, хостинг чата, планировщик UI-потока, реализация `RevitGateway` |
| `tests/RevitIntelligentChat.Core.Tests` | 17 модульных тестов ядра (xUnit, `net10.0`) |
| `docs/` | Архитектура, использование, безопасность, тестирование, исследование MCP и каталог инструментов |

## Сборка

Требуется .NET SDK 11 (для `net10.0`), .NET 8 для целей `net8.0-windows` и .NET Framework 4.8 для `net48` (ставится вместе с Revit или Visual Studio Build Tools).

Конфигурации: `Release R20`, `R21`, `R22`, `R23`, `R24`, `R25`, `R26`, `R27` (и аналогичные `Debug …`). Обычные `Debug`/`Release` без года собирают Revit 2025.

```powershell
dotnet build src\RevitIntelligentChat.Plugin\RevitIntelligentChat.Plugin.csproj -c "Release R22"
dotnet test tests\RevitIntelligentChat.Core.Tests\RevitIntelligentChat.Core.Tests.csproj -c Release
```

Выход: `src\RevitIntelligentChat.Plugin\bin\<Debug|Release>\<год>\` — `RevitIntelligentChat.dll`, `.pdb`, `.addin`, `bridge\` (мост для внешних движков). Для `net8.0`/`net10.0` рядом лежат `deps.json`/`runtimeconfig.json`.

Debug-сборка автоматически устанавливается в профиль пользователя:
`%APPDATA%\Autodesk\Revit\Addins\<год>\RevitIntelligentChat.addin` и `...\<год>\RevitIntelligentChat\`. Release-сборка только пишет файлы в `bin\Release\<год>\`; для установки скопируйте `.addin` в корень `Addins\<год>` (в нём путь `RevitIntelligentChat\RevitIntelligentChat.dll`), а DLL, PDB и `bridge\` — в `Addins\<год>\RevitIntelligentChat\`.

## Быстрый старт

1. Соберите и установите надстройку для нужной версии Revit.
2. Запустите Revit, откройте модель и нажмите **RevitIntelligentChat → Чат с ИИ** (в англоязычном Revit — **Chat with AI**). Панель откроется справа.
3. В настройках чата выберите провайдера и модель (OpenAI-совместимый API, OpenRouter, локальный шлюз и т. п.) и укажите ключ.
4. Для первого знакомства спросите: «Что в модели?», «Покажи параметры выделенного», «Проверь здоровье модели».
5. Для работы с нормами и регламентами поднимите EzRag и добавьте его: **Settings → Extensions → Add a knowledge base…** (адрес `localhost:8765`, ключ со вкладки **Connect** EzRag).

Подробнее: [docs/usage.md](docs/usage.md).

## Документация

- [docs/architecture.md](docs/architecture.md) — архитектура, потоки, транзакции, совместимость с Newtonsoft.Json и версиями Revit.
- [docs/usage.md](docs/usage.md) — установка, настройка, режимы работы, база знаний EzRag, устранение неполадок.
- [docs/tools.md](docs/tools.md) — справочник всех 112 инструментов с параметрами и описаниями.
- [docs/mcp-research.md](docs/mcp-research.md) — обзор популярных Revit MCP-серверов, результаты декомпиляции NonicaTab PRO и что из них взято и какие пробелы закрыты.
- [docs/security.md](docs/security.md) — модель угроз и защитные механизмы.
- [docs/testing.md](docs/testing.md) — что и как проверялось, включая живые прогоны в Revit 2020–2024 и 2027.
- [CHANGELOG.md](CHANGELOG.md) — история изменений.

## Лицензия

Apache-2.0 (указана в `Directory.Build.props`).
