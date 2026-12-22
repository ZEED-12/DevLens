# DevLens: how it is built

Windows desktop app (.NET 8, WPF, SQLite). Local-first: nothing leaves your machine unless you review a context package and consent.

## Run / build / test
- Run: `dotnet run --project src/DevLens.Desktop`
- Test: `dotnet test` (all) or `tools/test-fast.sh` (parallel) · Release zip: `pwsh tools/build-release.ps1` · Install: `tools/install.ps1`
- Data: `%LOCALAPPDATA%\DevLens` (override with `DEVLENS_DATA`). Screenshots/UI smoke run: `DevLens.Desktop.exe --shots <dir>`.

## Architecture (src/)
Core (models, token estimator) · Database (EF Core SQLite + FTS5) · Infrastructure (importers) · CodeIntelligence (indexer, Roslyn, search, context budget) ·
ProjectGraph (lazy tree, relation analysis, connections) · MergeEngine (planner, diff, isolated apply, validate, rollback, modification service) ·
ReverseEngineering (PE/ELF static analyzer, external tools) · AI (.zplugin, plugin manager, providers, DPAPI key store) · Desktop (WPF/MVVM).

## Database
Tables: Projects, Files, Symbols, Dependencies, Runs, Connections, NodeMetas, Operations, Plugins + virtual `chunk_fts2` (FTS5) and `chunk_map`.

## .zplugin specification (v1)
ZIP with `manifest.json` (+ optional `signature.json`, assets). Declarative only — **no code from a plugin is ever executed**.
```json
{ "id":"devlens.ollama","name":"Ollama","version":"1.0.0","author":"you","kind":"ai-provider","minHostVersion":"1.0.0",
  "permissions":["network:localhost"],
  "provider":{"type":"ollama|openai-compatible|...","baseUrl":"http://localhost:11434","defaultModel":"...","auth":"none|apikey"} }
```
Rules: `baseUrl` must be https or http on localhost; a `network:<host>` permission must match it. Signature: RSA-SHA256 over a hash of all entries (except `signature.json`); statuses `unsigned`, `signed-untrusted`, `signed-trusted` (key fingerprint in `trusted-publishers.txt`), `invalid` (rejected).
Pack: `DevLens.Desktop.exe --pack-plugin <srcDir> <out.zplugin> <publisher>`. Examples in `plugins/`.
SDK = this spec + `Zplugin`/`IAiProvider` types in `src/DevLens.AI`.

## Honest limits
- Not implemented: Tree-sitter/LSP, semantic/vector search, dynamic analysis, binary patching, MSI installer (zip + install.ps1 instead), online marketplace, OAuth sign-in (providers don't offer it for consumer subscriptions; local runtimes + optional API keys are supported).
- Non-C# symbols are regex-based. Dependency resolution covers C#, JS/TS, Python, Java/Kotlin, C/C++, Go, Rust, Lua by static analysis; other languages: pick the files yourself.
- `AppRecovery` copies the program to `original` and writes one C# project per own assembly (libraries by others stay as files). `RecoveryBuild` builds the result, repairs known decompiler mistakes, and falls back to the original file for a library that does not build; it reports which.
- A second proposal for a file that already has one waiting is added to it, and approval applies only what was shown.
- Binaries are never executed. Native code is shown as summarised/annotated assembly, not recovered C. .NET is decompiled to C#; obfuscated code stays obfuscated. Only x86/x64 is disassembled.

## New project (v2)
Pick parts of 2+ projects → live coloured tree of the result → an AI (through MCP, one provider, or all providers together) marks suggested changes on the tree → approve → exactly 10 questions → build into a new folder (sources are never written) + `DEVLENS_BUILD.md` brief. Edits the AI writes afterwards wait in Approvals. Engine: `MergeEngine/Composer.cs`, `DependencyResolver.cs`; UI: `Desktop/BuilderVm.cs`, `NewProjectView.xaml`.

Home shows the MCP state (server answered + chosen AI linked; "in use now" comes from `mcp-live/<pid>.txt`, written by the server). The built-in runner (in `src/DevLens.Desktop`) runs the installed AI command-line app with the user's own login, only DevLens MCP tools allowed (no file or shell tools), so review/write/binary questions need one press. Real end-to-end check: `DevLens.Desktop.exe --try-ai <dir>` (uses the AI account; `DEVLENS_TRY=bin` for the binary question).

## Reverse engineering (v2)
`ReverseEngineering/NativeImage.cs` (Iced: functions, calls, API/string references for PE and ELF x86/x64) and `BinarySession.cs` (overview, code, uses, strings, compare two versions, export to a project: .NET → C#, single-file bundles, Electron asar, native → annotated asm).

## Skills and rules
`Core/SkillBook.cs` embeds `Core/Skills/*.md`. Rules go out in the MCP `instructions`; `devlens_skill` returns one skill; the same skills are served as MCP prompts. See [SKILLS.md](SKILLS.md).

## MCP v2
13 tools: skill, projects, context, outline, read (several symbols), search, changes, memory, cache_put, propose_edit, map, binary, build. v1 names still work. Over stdio, code already sent and unchanged is not resent (`fresh=true` resends). Real usage is counted in `TokenStats` and shown on Home.
Measured on DevLens' own source (~4 chars/token), against reading the same files whole: outline −94%, one method −96%, outline + method −89%, context −94% (worst single question −86%), search −99%; rules and tool list ≈1.4k tokens per chat. Quality on 27 questions: right code shown for 21, exact location given for 26. Small files save less: 90% is an average, not a guarantee.
Security: secret files not indexed, output redacted, loopback HTTP + bearer token, Origin rejected, network paths rejected, edits only after approval.
