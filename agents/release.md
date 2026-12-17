# NaSeqMen Release & Packaging Rules

> **Authoritative (`STOP`):** Governs version bumps, `CHANGELOG.md`, `Publish-Release.ps1`, installer builds, and `.github/workflows/`. Full guide: [`readme_releasing.md`](../docs/readme_releasing.md).

1. **Never commit, tag, or push** unless explicitly requested by the owner.
2. **Single source of version:** `Directory.Build.props` (`<VersionMajor>`, `<VersionMinor>`, `<VersionPatch>`).
3. **Strict release gate (`release.yml`):**
   - Git tag `vX.Y.Z` must match `Directory.Build.props`.
   - Root `CHANGELOG.md` must contain a non-empty `## X.Y.Z` section (`generate_release_notes: false`).
4. **Mandatory publish settings (`scripts/Publish-Release.ps1`):**
   - Target `win-x64` self-contained `.NET 11` (`PublishTrimmed=false`, `PublishSingleFile=false` required for Roslyn `C# Function` and dynamic `PluginLoader`).
   - External plugins stage into `plugins\<PluginName>\` without duplicating `NaSeqMen.Core.dll` or runtime binaries.
   - **Never** bundle `interception.dll` or the `oblitum/Interception` installer in releases.
   - Produces Portable ZIP (`portable.mode`), Inno Setup 6 Setup EXE (`installer/NaSeqMen.iss`), and `SHA256SUMS.txt`.
5. **Zero cross-repo path coupling (`NaBrIks/.github` standard):** Build cleanly from an isolated `git clone`; never commit sibling `<ProjectReference>` (`../`) paths into `.csproj` or `.slnx`.
6. **NuGet feeding (`PackNuGet.ps1` when shipping packages):** Follow `C:\GitKOE\esp32\.github\docs\packaging-and-dependencies.ru.md` (`C:\GitKOE\local\nuget` during dev, `NuGet.org` for public release; never GitHub Packages).
