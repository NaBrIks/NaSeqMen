# PLAN_20261115-5_engine: Runtime, Contracts, and C# Scripting (V1 Alpha)

[Русский](PLAN_20261115-5_engine_alpha-runtime-and-scripting.ru.md)

Status: **closed** (historical V1 alpha runtime specification; current V2 architecture lives in [`agents/architecture.md`](../../agents/architecture.md)).

Historical runtime specification (2026-11-15) covering process isolation between `Executor` and editors, transient signal routing without retained value stores or replay, bounded live diagnostic queues (`2048` processing / `512` client buffer), Roslyn 4.14 `C#` execution as trusted local code, dry-run suppression semantics, paired `down`/`up` ownership cleanup, and .NET 11 target selection.
