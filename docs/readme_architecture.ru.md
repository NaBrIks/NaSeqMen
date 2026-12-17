# Архитектура NaSeqMen

[English](readme_architecture.md)

Это руководство описывает актуальную архитектуру V2 самоописанного графа, реализованную в `src/`. Исторические спецификации первой альфы v1 перенесены в архив планов [`docs/plans/`](plans/PLAN_20261115_core_alpha-implementation.ru.md).

## Базовые принципы

- **Универсальность без привязки к стенду:** ядро, веб-редактор и модули не содержат зашитых VID/PID, имён каналов и персональных схем. Конкретные устройства, тэги и связи задаются только в пользовательском `workspace.json`.
- **Единый экземпляр хоста в трее (`NaSeqMen.Host`, `.NET 11`):** работает в системном трее Windows и объединяет loopback HTTP/SSE API, точку MCP (`/mcp`), веб-редактор и `OverlayWindowManager` на `http://127.0.0.1:17980`. Движок `FlowEngine` работает автономно даже без открытых окон.
- **Отсутствие общего хранилища прошлых значений:** поток данных в графе транзитный. Действуют только узкие явные исключения (снимок удерживаемых модификаторов ввода — [`readme_input_state.ru.md`](readme_input_state.ru.md); присутствие процессов для чат-адаптеров — [`ADR_20261215_plugins_desktop-agent-chat-adapters.ru.md`](adr/ADR_20261215_plugins_desktop-agent-chat-adapters.ru.md); геометрия оверлейных окон — [`ADR_20261216_host_overlay-panel-windows.ru.md`](adr/ADR_20261216_host_overlay-panel-windows.ru.md)).

## Общая схема

```mermaid
flowchart TB
    Browser["Браузер / ярлыки (http://127.0.0.1:17980)"] <-->|"HTTP + SSE"| Host
    Overlays["Плавающие окна WebView2 (OverlayWindowManager)"] <-->|"GET /overlay/{nodeId} + /api/events"| Host
    Mcp["Внешние агенты (/mcp)"] <-->|"Streamable HTTP MCP"| Host
    Host["NaSeqMen.Host (Трей + ASP.NET Core .NET 11)"] --> Engine["NaSeqMen.Engine (FlowEngine, NodeRegistry, PluginLoader)"]
    Engine --> Core["NaSeqMen.Core (INode, FlowMessage) + NaTagBus (NuGet)"]
    Engine --> BuiltIn["Встроенные модули (Basic, Controls, Scripting/Roslyn)"]
    Engine --> Plugins["plugins/* (Interception, OBS, Windows, NaFlexDeck, Codex, Antigravity)"]
```

## Самоописанный граф и шина `NaTagBus`

- **Самоописание узлов (`INode`, `NodeBase`, `NodeTypeDescriptor`):** каждый узел публикует типизированные порты (`PortDefinition`), схему параметров (`ParameterDefinition`), метаданные виджета и живой каталог доступных точек (`TagDescriptor`).
- **Поток `TagFrame` (`NaTagBus`, [`ADR_20261217_core_tag-frames-and-cbor-stream`](adr/ADR_20261217_core_tag-frames-and-cbor-stream.ru.md)):**
  - Проводные примитивы и гибридный CBOR-кодек (`TagFrame`, `TagDescriptor`, `MqttTagPath`, `AudioMeterReading`, `TagFrameCborCodec`) вынесены в самостоятельную MIT-библиотеку `NaTagBus` (`.NET` NuGet + `C++17` ESP-IDF/CMake) для совместного использования в `NaSeqMen` и контроллерах.
- **Парадигма UI-узлов (`ADR_20261216_host_overlay-panel-windows`):**
  - Виджеты (`controls.vu-meter`, `controls.slider`, `controls.button`, `desktop.chat-panel`, `obs.status`, `controls.overlay-panel`) используют один и тот же HTML/CSS/JS-код на холсте схемы, по прямому URI `/overlay/{nodeId}`, в составной CSS-сетке `Overlay Panel` и в плавающих окнах `WebView2` на общей среде `CoreWebView2Environment`.

## Модули и динамические плагины

Встроенные узлы (`NaSeqMen.Nodes.Basic`, `NaSeqMen.Nodes.Controls`, `NaSeqMen.Nodes.Scripting`) входят в поставку хоста, а внешние интеграции собираются в отдельные сборки и подхватываются `PluginLoader` (через `AssemblyLoadContext` с общими `NaSeqMen.Core`, `NaTagBus` и `NaSeqMen.Nodes.Scripting`) из `<AppDir>\plugins\<PluginName>\` и `%APPDATA%\NaSeqMen\plugins\`.
