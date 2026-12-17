# Документация NaSeqMen

[English](README.md) · [Главный README](../README.ru.md) · [История изменений](../CHANGELOG.md) · [Происхождение и лицензии](../PROVENANCE.md)

У английской и русской версий документа общее базовое имя: `<stem>.md` (EN) и `<stem>.ru.md` (RU). Правила жанров и именования — в [`agents/documentation.md`](../agents/documentation.md).

## Архитектура и руководства (`readme_*`)

- **Обзор архитектуры:** [RU](readme_architecture.ru.md) · [EN](readme_architecture.md)
- **Локализация и встроенная справка узлов:** [RU](readme_localization.ru.md) · [EN](readme_localization.md)
- **Принципы интерфейса (стандарт TechnicalShell):** [RU](readme_ui_principles.ru.md) · [EN](readme_ui_principles.md)
- **Интеграция UI.TechnicalShell:** [RU](readme_technical_shell.ru.md) · [EN](readme_technical_shell.md)
- **Граница состояния модификаторов ввода:** [RU](readme_input_state.ru.md) · [EN](readme_input_state.md)
- **Последовательности событий:** [RU](readme_event_sequences.ru.md) · [EN](readme_event_sequences.md)
- **Релизы, сборка пакетов и CI:** [RU](readme_releasing.ru.md) · [EN](readme_releasing.md)

## Архитектурные решения (`adr/`)

Неизменяемые записи о принятых решениях и отвергнутых альтернативах:
- [`ADR_20261215_plugins_desktop-agent-chat-adapters`](adr/ADR_20261215_plugins_desktop-agent-chat-adapters.ru.md) · [EN](adr/ADR_20261215_plugins_desktop-agent-chat-adapters.md)
- [`ADR_20261216_host_overlay-panel-windows`](adr/ADR_20261216_host_overlay-panel-windows.ru.md) · [EN](adr/ADR_20261216_host_overlay-panel-windows.md)
- [`ADR_20261217_core_tag-frames-and-cbor-stream`](adr/ADR_20261217_core_tag-frames-and-cbor-stream.ru.md) · [EN](adr/ADR_20261217_core_tag-frames-and-cbor-stream.md)
- [`ADR_20261217-2_docs_genres-and-naming`](adr/ADR_20261217-2_docs_genres-and-naming.ru.md) · [EN](adr/ADR_20261217-2_docs_genres-and-naming.md)

## Планы (`plans/`), идеи (`ideas/`) и ревью (`reviews/`)

- **В работе:** [`PLAN_20261209_plugins_naflexdeck-integration`](plans/PLAN_20261209_plugins_naflexdeck-integration.ru.md) · [EN](plans/PLAN_20261209_plugins_naflexdeck-integration.md)
- **Закрытые планы перехода и первой альфы:** [`PLAN_20261116-2_core_self-describing-graph`](plans/PLAN_20261116-2_core_self-describing-graph.ru.md) · [`PLAN_20261116_docs_alpha-handoff`](plans/PLAN_20261116_docs_alpha-handoff.ru.md) · [`PLAN_20261115_core_alpha-implementation`](plans/PLAN_20261115_core_alpha-implementation.ru.md)
- **Идеи:** [`IDEA_20261115_nodes_input-events-and-sequences`](ideas/IDEA_20261115_nodes_input-events-and-sequences.ru.md) · [EN](ideas/IDEA_20261115_nodes_input-events-and-sequences.md)
- **Исторические ревью и проверки (неизменяемые):** [`REVIEW_20261115_core_alpha-audit`](reviews/REVIEW_20261115_core_alpha-audit.ru.md) · [`REVIEW_20261115-2_core_alpha-verification`](reviews/REVIEW_20261115-2_core_alpha-verification.ru.md)

## Правила для агентов (`agents/`, только EN)

- [documentation.md](../agents/documentation.md) · [architecture.md](../agents/architecture.md) · [localization.md](../agents/localization.md) · [ui-principles.md](../agents/ui-principles.md) · [release.md](../agents/release.md)
