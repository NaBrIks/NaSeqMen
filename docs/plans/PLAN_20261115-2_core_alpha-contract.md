# PLAN_20261115-2_core: First Alpha Contract (Historical)

[Русский](PLAN_20261115-2_core_alpha-contract.ru.md)

Status: **closed** (v1 alpha specification; current V2 architecture lives in [`agents/architecture.md`](../../agents/architecture.md)).

Historical contract from 2026-11-15 defining the V1 split-process HTTP + WebSocket loopback executor (`127.0.0.1:17963` with `X-NaSeqMen-Token`) and HTML editor proxy (`127.0.0.1:17964`), shared DTO contract (`NaSeqMen.Contracts`), fixed-column V1 node roles (`source`, `condition`, `transform`, `script`, `action`), diagnostic stages, and `DryRun` suppression guarantees. Superseded by V2 unified `NaSeqMen.Host` (`127.0.0.1:17980`) and self-describing `INode` architecture.
