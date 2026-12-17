# PLAN_20261116-2_core: Self-Describing Graph Architecture Plan

[Русский](PLAN_20261116-2_core_self-describing-graph.ru.md)

Status: **closed** (implemented in V2; see [`agents/architecture.md`](../../agents/architecture.md) and [`readme_architecture.md`](../readme_architecture.md)).

Date: 2026-11-16 (recorded at tag `v0.0.1`, commit `17a766b`, prior to the V2 rewrite).

## Core Transition Decisions

1. Product universality: all hardware instances, interfaces, bindings, connections, and actions live in user configuration — never hardcoded to developer hardware.
2. Self-describing nodes (`INode`) publish ports, parameter schemas, operations, events, and capabilities over the host API.
3. Fixed V1 columns (`Source / Event / Action / Destination`) are optional visual groupings, no longer runtime constraints.
4. Arbitrary named multi-input/multi-output nodes, multi-branch `Switch` with `Default`, and live C# Roslyn functions are first-class citizens.
5. `Interception` is an ordinary plugin (`INodePlugin`) and must not dictate core graph schemas.
6. `NaSeqMen.Host` owns execution independently of any open UI; WebView2 overlays and browser tabs share one HTML frontend.

## Phased Rollout Covered (Stages 1–6)

- **Stage 1:** Minimal self-describing contract (`INode`, typed ports, dynamic port catalogs, compatibility validation on deploy).
- **Stage 2:** Roslyn C# functions with named outputs, structured errors, and rollback-safe compilation.
- **Stage 3:** Free-form visual canvas editor, port inspection, and bounded live debugging.
- **Stage 4:** OBS WebSocket v5 client migration onto the self-describing contract.
- **Stage 5:** Complete `Interception` plugin adapter with unified device servicing, suppression, and PnP hot-plug recovery.
- **Stage 6:** Clean V2 workspace migration and live host verification.
