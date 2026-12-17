# Releases, Builds, and CI (NaSeqMen)

[Русский](readme_releasing.ru.md)

This guide defines versioning, local distribution builds, automated CI checks, and GitHub Release publishing for NaSeqMen.

---

## 1. Branch Model & Release Trigger

**Adopted model:** single working branch `main` + releases triggered by Git tags `vX.Y.Z` (e.g. `v0.1.0`).

- Regular commits and pushes to `main` run only **`ci.yml`** (build + automated tests + frontend syntax check) and **never** publish a release.
- Publishing runs only when a tag matching **`v*`** is pushed (or via manual `workflow_dispatch`) through **`release.yml`**.
- **CI never invents versions:** version bump, `CHANGELOG.md` entry, and build integrity are verified locally in a commit before tagging.

---

## 2. Single Source of Version & `CHANGELOG.md`

- Product version lives in root [`Directory.Build.props`](../Directory.Build.props) (`<VersionMajor>`, `<VersionMinor>`, `<VersionPatch>`), feeding `<Version>`, `<AssemblyVersion>`, `<FileVersion>`, and `<InformationalVersion>`.
- Release notes live in root [`CHANGELOG.md`](../CHANGELOG.md) under `## X.Y.Z` headings.
- **`release.yml` pre-publish gates:**
  1. Tag `vX.Y.Z` (without `v`) **must match** `Directory.Build.props`.
  2. `CHANGELOG.md` **must contain** a non-empty `## X.Y.Z` section.
  3. GitHub Release body is taken verbatim from that section (`generate_release_notes: false`).

---

## 3. Distribution Formats (Self-Contained .NET 11, No Runtime Required)

Target platform: **Windows 10 / 11 (x64)** (`SelfContained=true`, `RuntimeIdentifier=win-x64`).

### Mandatory publish constraints
- **`PublishTrimmed=false`** and **`PublishSingleFile=false`** for `NaSeqMen.Host`:
  1. `C# Function` (Roslyn `Microsoft.CodeAnalysis.CSharp.Scripting`) compiles user scripts against real disk assemblies.
  2. `PluginLoader` loads external plugins dynamically from `plugins\<PluginName>\` into isolated `AssemblyLoadContext` instances sharing `NaSeqMen.Core.dll`.
- Remove `*.pdb` and `*.xml` (`DebugType=none`).
- External plugins stage into `plugins\<PluginName>\` without duplicating `NaSeqMen.Core.dll` or runtime binaries.
- `interception.dll` and the `oblitum/Interception` driver are **never included** in archives or installers (see [`THIRD_PARTY_NOTICES.md`](../THIRD_PARTY_NOTICES.md)).

### Release Artifacts `vX.Y.Z`

| Artifact | Purpose | `workspace.json` Location |
| --- | --- | --- |
| `NaSeqMen-vX.Y.Z-win-x64-portable.zip` | Extract & run without elevation; includes `portable.mode` marker | Next to `NaSeqMen.Host.exe` (`workspace.json`) |
| `NaSeqMen-vX.Y.Z-win-x64-setup.exe` | **Inno Setup 6** installer (EN + RU, `app.ico`, default per-user `%LOCALAPPDATA%\Programs\NaSeqMen`, optional disabled-by-default autostart, clean uninstall) | `%APPDATA%\NaSeqMen\workspace.json` |
| `SHA256SUMS.txt` | SHA-256 checksums for all artifacts | — |

### Runtime Behavior
1. **Workspace resolution (`Program.cs`):** explicit `NASEQMEN_WORKSPACE` → repo `local/workspace-v2.json` (when running from source) → `<AppDir>\workspace.json` (`portable.mode`) → `%APPDATA%\NaSeqMen\workspace.json` (plus `%APPDATA%\NaSeqMen\plugins\` and `%APPDATA%\NaSeqMen\locales-override\`).
2. **CLI flags:** `--no-browser` suppresses opening the default browser on startup; `--no-tray` disables the tray icon (for headless/CI smoke checks).

---

## 4. Shared Build Script & GitHub Actions

Local builds and CI execute the exact same script (`scripts/Publish-Release.ps1` / `scripts/Publish-Release.cmd`):
1. Stops `NaSeqMen.Host.exe` processes running from the target staging directory.
2. Reads version from `Directory.Build.props` (or `-Version`).
3. Publishes `Release` self-contained `win-x64` host and external plugins into `.publish\stage\`.
4. Copies `wwwroot/`, `locales/`, `LICENSE`, `THIRD_PARTY_NOTICES.md`, `README.md`, `README.ru.md`; strips `*.pdb`/`*.xml`.
5. Builds **Portable ZIP** (`portable.mode`).
6. Compiles `installer/NaSeqMen.iss` with Inno Setup 6 (`ISCC.exe`) → **Setup EXE**.
7. Writes `SHA256SUMS.txt` in `.publish\release\`.

- **`.github/workflows/ci.yml`:** runs on `push` to `main` and `pull_request` (`dotnet restore`, `dotnet build src/NaSeqMen.slnx -c Release`, `dotnet run --project src/NaSeqMen.Tests`, and `node --check` on JS files).
- **`.github/workflows/release.yml`:** runs on `v*` tag push / `workflow_dispatch`, runs tests, invokes `scripts/Publish-Release.ps1`, smoke-tests the published self-contained host (`--no-tray --no-browser`), and uploads release assets.

---

## 5. New Release Checklist

> Agents **never commit, tag, or publish** without an explicit owner instruction.

1. Confirm clean working tree, green tests (`dotnet run --project src/NaSeqMen.Tests`), and zero personal paths/secrets in committed files.
2. Update `<Version*>` in `Directory.Build.props`.
3. Add `## X.Y.Z` section to `CHANGELOG.md`.
4. Run `scripts/Publish-Release.ps1` locally and verify Portable ZIP & Setup EXE (`plugins/`, EN/RU `?` docs, `C# Function`, `%APPDATA%\NaSeqMen`).
5. Commit and push to `main`.
6. After owner confirmation, tag and push `git tag vX.Y.Z && git push origin vX.Y.Z`, then verify the GitHub Release assets.
