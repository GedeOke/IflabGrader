# IFLab Grader CLI Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a modern .NET 10 CLI (`iflab-grader`) using the Repository Pattern, NLog (with as-is API request/response logging), and a local Antigravity workspace generator to automate IFLab Moodle grading and Google Sheets/Drive `.xlsx` synchronization.

**Architecture:** Clean 4-project .NET 10 solution (`Core`, `Infrastructure`, `Application`, `Cli`) plus `Tests`. `Core` holds config models, domain entities, pure grading/matching rules, and repository interfaces; `Infrastructure` implements Moodle AJAX/HTML repositories, dual Google Sheets/Drive `.xlsx` spreadsheet repository, NLog `ApiLoggingDelegatingHandler`, and Antigravity workspace/audit repositories; `Application` orchestrates `scan`, `fetch`, `review`, and `push`; `Cli` wires `System.CommandLine`, `Spectre.Console`, `NLog`, and `appsettings.json`.

**Tech Stack:** .NET 10 (`net10.0`), `System.CommandLine`, `Spectre.Console`, `NLog.Extensions.Logging`, `AngleSharp`, `Google.Apis.Sheets.v4`, `Google.Apis.Drive.v3`, `ClosedXML`, `xUnit`.

**Spec:** `docs/superpowers/specs/2026-12-06-iflab-grader-design.md`

## Global Constraints

- Target runtime: `.NET 10` (`net10.0`).
- Zero hardcoded API URLs or endpoint paths in C# code; all base URLs, paths, Antigravity project name, and grading prompt instructions come from `appsettings.json`.
- Score scale in BOTH Moodle and Google Sheets is always `1–10` (`0` for non-submitters after `duedate`, `1` for LA plagiarism); never multiply by 10 even when Moodle `max_grade=100`.
- `push` defaults to `--dry-run`; real mutations require explicit `--apply`.
- `push` NEVER modifies identity columns (`NPM`, `NAMA`, `ASISTEN`, `KELAS`) in spreadsheets.
- NLog writes concise process logs to `logs/app-${shortdate}.log` and verbatim as-is HTTP API request/response payloads to `logs/api-${shortdate}.log` (`logs/`, `appsettings.json`, `secrets/` are gitignored).
- Git workflow: commit docs on `main`, create branch `feature/iflab-grader-cli` from `main` before writing code, use `<Prefix>::<message>` commit format (`[Add]::`, `[Update]::`, `[Hotfix]::`, `[Delete]::`), and never run `git push` without explicit user instruction.

## Review Focus

1. **Shifted NPMs (`3IA20`):** Sheet row has Name matching Moodle Student A while Sheet NPM points to Moodle Student B -> `DualKeyStudentMatcher` must bind to Student A with `NpmMismatchWarning`, never Student B (pinned in Task 2).
2. **Pre-filled `0` templates (`3IA19`) vs already-graded `0`:** Non-submitter with `0` in Sheet and `!has_moodle_grade` after `duedate` -> `NeedsAutoZero`; once `has_moodle_grade=true` in Moodle -> `AlreadyGraded` (no infinite loop; pinned in Task 6).
3. **Trailing tables & similar assistant names (`GEDE PUTU` vs `GEDE OKE`):** Parser must forward-fill merged `ASISTEN`/`KELAS`, stop when sequential `No` table ends, and exact-match `Assistant.Name` case-insensitively (pinned in Task 4).
4. **Double-JSON-encoded `jsonformdata` & non-empty Moodle validation response:** `MoodleGradeSubmitter` must double-encode `jsonformdata` and treat non-empty response array as failure rather than silent success (pinned in Task 3).
5. **Binary vs text API logging in `ApiLoggingDelegatingHandler`:** Text/JSON/form API bodies must be logged verbatim as-is, while `application/pdf` and `.xlsx` binary streams must log `<binary bytes=...>` without corrupting log files (pinned in Task 3).

---

### Task 1: Solution Scaffolding, Config Models, NLog Setup, and Feature Branch

**Files:**
- Create: `IflabGrader.sln`
- Create: `src/IflabGrader.Core/IflabGrader.Core.csproj`
- Create: `src/IflabGrader.Infrastructure/IflabGrader.Infrastructure.csproj`
- Create: `src/IflabGrader.Application/IflabGrader.Application.csproj`
- Create: `src/IflabGrader.Cli/IflabGrader.Cli.csproj`
- Create: `tests/IflabGrader.Tests/IflabGrader.Tests.csproj`
- Create: `src/IflabGrader.Core/Config/AppSettings.cs`
- Create: `src/IflabGrader.Cli/appsettings.example.json`
- Create: `src/IflabGrader.Cli/nlog.config`
- Test: `tests/IflabGrader.Tests/Config/AppSettingsTests.cs`

**Interfaces:**
- Produces: `AppSettings`, `MoodleSettings`, `MoodleEndpoints`, `AssistantSettings`, `GoogleSettings`, `GoogleEndpoints`, `AntigravitySettings` (`ProjectName`, `WorkspaceRoot`, `PromptInstructions`), `GradingSettings`, `SpreadsheetEntry` (all bound cleanly via `Microsoft.Extensions.Configuration`).

- [ ] **Step 1: Commit docs on `main` and create branch `feature/iflab-grader-cli`**
  Run: `git add .gitignore docs/ && git commit -m "[Add]::initial project docs, design spec, and implementation plan" && git checkout -b feature/iflab-grader-cli`
  Expected: On branch `feature/iflab-grader-cli`.

- [ ] **Step 2: Scaffold .NET 10 solution, 4 `src/` projects, and `tests/IflabGrader.Tests` with NuGet packages**
  Install packages: `Microsoft.Extensions.Hosting`, `Microsoft.Extensions.Configuration.Json`, `Microsoft.Extensions.Configuration.EnvironmentVariables`, `NLog.Extensions.Logging`, `System.CommandLine`, `Spectre.Console`, `AngleSharp`, `Google.Apis.Sheets.v4`, `Google.Apis.Drive.v3`, `ClosedXML`, `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`.

- [ ] **Step 3: Write failing config binding test in `tests/IflabGrader.Tests/Config/AppSettingsTests.cs`**
  Assert `appsettings.example.json` binds into `AppSettings` with non-empty `Moodle.BaseUrl`, `Moodle.Endpoints.LoginPath == "/login/index.php"`, `Moodle.Endpoints.AjaxServicePath == "/lib/ajax/service.php"`, `Google.Endpoints.SheetsApiBaseUrl`, `Antigravity.ProjectName`, `Antigravity.PromptInstructions`, `Grading.LatePenaltyPoints == 1`, `Grading.MaxScore == 10`, and `Spreadsheets.Count >= 1`.

- [ ] **Step 4: Run test to verify failure**
  Run: `dotnet test --filter AppSettingsTests`
  Expected: FAIL (`AppSettings` not defined).

- [ ] **Step 5: Implement `AppSettings.cs`, `appsettings.example.json`, and `nlog.config`**
  Configure `nlog.config` with two file targets (`logs/app-${shortdate}.log` for `IflabGrader.*` Info+, `logs/api-${shortdate}.log` with `final="true"` for logger `ApiLogger`).

- [ ] **Step 6: Run test to verify pass**
  Run: `dotnet test --filter AppSettingsTests`
  Expected: PASS.

- [ ] **Step 7: Commit**
  Run: `git add -A && git commit -m "[Add]::solution scaffolding, AppSettings config models, and NLog setup"`

---

### Task 2: Core Domain Models, Repository Interfaces, and Pure Business Rules

**Files:**
- Create: `src/IflabGrader.Core/Domain/Models.cs`
- Create: `src/IflabGrader.Core/Repositories/IRepositories.cs`
- Create: `src/IflabGrader.Core/Rules/ModuleClassifier.cs`
- Create: `src/IflabGrader.Core/Rules/FinalMeetingDetector.cs`
- Create: `src/IflabGrader.Core/Rules/CyclicLaShiftRule.cs`
- Create: `src/IflabGrader.Core/Rules/LatePenaltyCalculator.cs`
- Create: `src/IflabGrader.Core/Rules/DualKeyStudentMatcher.cs`
- Create: `src/IflabGrader.Core/Rules/SmartCourseMatcher.cs`
- Test: `tests/IflabGrader.Tests/Rules/CoreRulesTests.cs`

**Interfaces:**
- Consumes: `AppSettings`, `GradingSettings` from Task 1.
- Produces:
  - `ModuleClassifier.Classify(string moduleName) -> AssignmentKind?` (`Activity`, `LaporanAkhir`, or `null` for Ujian/other)
  - `FinalMeetingDetector.DetectFinalMeeting(IReadOnlyList<CourseSection> sections, int? overrideTotal) -> int?`
  - `CyclicLaShiftRule.GetTargetColumn(AssignmentKind kind, int meetingNumber, int? finalMeeting) -> SheetColumnTarget?`
  - `LatePenaltyCalculator.CalculateFinalScore(int rawScore, bool isLate, bool isPlagiarism, GradingSettings settings) -> int`
  - `DualKeyStudentMatcher.Match(StudentSheetRow row, IReadOnlyList<ParticipantInfo> participants) -> StudentMatchResult`
  - `SmartCourseMatcher.MatchCourse(string fileTitle, string tabName, string kelas, IReadOnlyList<CourseInfo> courses, int? courseIdOverride) -> CourseInfo?`
  - Repository interfaces: `IMoodleCourseRepository`, `IMoodleAssignmentRepository`, `IMoodleGradingRepository`, `ISpreadsheetRepository`, `IGradingBatchRepository`, `IAuditLogRepository`.

- [ ] **Step 1: Write failing unit tests in `tests/IflabGrader.Tests/Rules/CoreRulesTests.cs`**
  Cover:
  - All 10 observed naming variations (`Activity 1`, `ACT Pert 1`, `Keaktifan Pertemuan 1`, `Laporan Akhir Pert 2`, `LA 1`, `Soal Ujian` -> `null`).
  - `FinalMeetingDetector` with `sec=1..4` (including hidden `Pertemuan 4`) + `sec=5 UJIAN` -> returns `4`; without `Ujian` -> returns `null`.
  - `CyclicLaShiftRule`: `K` P1 -> `P1/K`; `LA` P1 (`N=4`) -> `P2/LA`; `LA` P4 (`N=4`) -> `P1/LA`; `LA` P4 when `N=null` -> `P5/LA`.
  - `LatePenaltyCalculator`: normal `8` -> `8`; late `8` with penalty `1` -> `7`; late `1` with floor `1` -> `1`; plagiarism (`isPlagiarism=true`) -> always `1` even if late.
  - **Review Focus #1**: `DualKeyStudentMatcher` when Sheet has `WILLYAM RICHARD WIJAYA` + NPM `50424436` (which belongs to `FARROQ AKMAL FAIROS` in Moodle) -> binds to Willyam's `userid` with `MatchStatus.NpmMismatchWarning` and records both NPMs.
  - `SmartCourseMatcher`: matches `("SBD 1 3IA20", "3IA20", "3IA20")` to `Sistem Basis Data 1 | 3IA20 | PTA 26/27`.

- [ ] **Step 2: Run test to verify failure**
  Run: `dotnet test --filter CoreRulesTests`
  Expected: FAIL.

- [ ] **Step 3: Implement domain models, repository interfaces, and all 6 rule classes**

- [ ] **Step 4: Run test to verify pass**
  Run: `dotnet test --filter CoreRulesTests`
  Expected: PASS.

- [ ] **Step 5: Commit**
  Run: `git add -A && git commit -m "[Add]::core domain models, repository interfaces, and grading rules"`

---

### Task 3: NLog `ApiLoggingDelegatingHandler` & Moodle Repositories

**Files:**
- Create: `src/IflabGrader.Infrastructure/Logging/ApiLoggingDelegatingHandler.cs`
- Create: `src/IflabGrader.Infrastructure/Moodle/MoodleSessionManager.cs`
- Create: `src/IflabGrader.Infrastructure/Moodle/MoodleRpcClient.cs`
- Create: `src/IflabGrader.Infrastructure/Moodle/MoodleHtmlParser.cs`
- Create: `src/IflabGrader.Infrastructure/Moodle/MoodleCourseRepository.cs`
- Create: `src/IflabGrader.Infrastructure/Moodle/MoodleAssignmentRepository.cs`
- Create: `src/IflabGrader.Infrastructure/Moodle/MoodleGradingRepository.cs`
- Test: `tests/IflabGrader.Tests/Infrastructure/ApiLoggingHandlerTests.cs`
- Test: `tests/IflabGrader.Tests/Infrastructure/MoodleRepositoriesTests.cs`

**Interfaces:**
- Consumes: `MoodleSettings`, `MoodleEndpoints`, `IMoodleCourseRepository`, `IMoodleAssignmentRepository`, `IMoodleGradingRepository`.
- Produces: Concrete Moodle repositories using `ApiLoggingDelegatingHandler` and `AngleSharp` HTML parsing.

- [ ] **Step 1: Write failing tests in `ApiLoggingHandlerTests.cs` and `MoodleRepositoriesTests.cs`**
  Cover:
  - **Review Focus #5**: `ApiLoggingDelegatingHandler` logs JSON request & response bodies verbatim as-is, and logs `<binary bytes=...>` for `application/pdf` responses.
  - `MoodleHtmlParser` extracts `logintoken`, `sesskey`, `assignid`, `contextid`, `intro` markdown, `introattachment` URLs, per-student PDF submission URLs, late status, and existing numeric grade from sample HTML fixtures.
  - **Review Focus #4**: `MoodleGradingRepository.SubmitGradeAsync` fetches `core_get_fragment` (`gradingpanel`), builds URL-encoded form with overridden `grade` (`1–10` as-is), double-JSON-encodes `jsonformdata`, posts to `{AjaxServicePath}?sesskey=...&info=mod_assign_submit_grading_form`, succeeds on `[]`, and throws/returns error on non-empty validation array.

- [ ] **Step 2: Run tests to verify failure**
  Run: `dotnet test --filter "ApiLoggingHandlerTests|MoodleRepositoriesTests"`
  Expected: FAIL.

- [ ] **Step 3: Implement `ApiLoggingDelegatingHandler`, `MoodleSessionManager`, `MoodleRpcClient`, `MoodleHtmlParser`, and the 3 Moodle repositories**
  Ensure every URL is composed from `MoodleSettings.BaseUrl` + `MoodleEndpoints.*` (zero hardcoded URLs).

- [ ] **Step 4: Run tests to verify pass**
  Run: `dotnet test --filter "ApiLoggingHandlerTests|MoodleRepositoriesTests"`
  Expected: PASS.

- [ ] **Step 5: Commit**
  Run: `git add -A && git commit -m "[Add]::NLog API as-is logger and Moodle repositories"`

---

### Task 4: Sheet Layout Parser & Dual Google Sheets / Drive `.xlsx` Repository

**Files:**
- Create: `src/IflabGrader.Infrastructure/Sheets/SheetLayoutParser.cs`
- Create: `src/IflabGrader.Infrastructure/Sheets/GoogleAuthProvider.cs`
- Create: `src/IflabGrader.Infrastructure/Sheets/GoogleSheetsClient.cs`
- Create: `src/IflabGrader.Infrastructure/Sheets/GoogleDriveXlsxClient.cs`
- Create: `src/IflabGrader.Infrastructure/Sheets/SpreadsheetRepository.cs`
- Test: `tests/IflabGrader.Tests/Infrastructure/SheetLayoutParserTests.cs`
- Test: `tests/IflabGrader.Tests/Infrastructure/SpreadsheetRepositoryTests.cs`

**Interfaces:**
- Consumes: `GoogleSettings`, `GoogleEndpoints`, `SpreadsheetEntry`, `ISpreadsheetRepository`.
- Produces:
  - `SheetLayoutParser.Parse(IReadOnlyList<IReadOnlyList<string>> grid, string assistantName) -> ParsedSheet`
  - `SpreadsheetRepository` implementing `ISpreadsheetRepository` (auto-routes `application/vnd.google-apps.spreadsheet` -> `GoogleSheetsClient` vs `.xlsx` -> `GoogleDriveXlsxClient` with `ClosedXML`).

- [ ] **Step 1: Write failing tests in `SheetLayoutParserTests.cs` and `SpreadsheetRepositoryTests.cs`**
  Cover:
  - **Review Focus #3**: 2-row header (`PERTEMUAN 1..8` + `TP/LP/LA/K`), merged-cell forward-fill for `ASISTEN` & `KELAS`, stopping at end of sequential `No` student table (ignoring trailing rows), exact case-insensitive match `"Gede Oke"` (excluding `"Gede Putu"`).
  - ClosedXML `.xlsx` in-memory update test verifying only the target `(row, col)` grade cell changes while `NPM`/`NAMA` and other cells stay untouched.
  - URL parser extracting `fileId` and `gid` from both native Google Sheets URLs and `rtpof=true&sd=true` `.xlsx` URLs.

- [ ] **Step 2: Run tests to verify failure**
  Run: `dotnet test --filter "SheetLayoutParserTests|SpreadsheetRepositoryTests"`
  Expected: FAIL.

- [ ] **Step 3: Implement `SheetLayoutParser`, `GoogleAuthProvider` (OAuth Desktop), `GoogleSheetsClient`, `GoogleDriveXlsxClient`, and `SpreadsheetRepository`**
  Attach `ApiLoggingDelegatingHandler` to Google API `HttpClientFactory` and pull base URLs from `GoogleEndpoints`.

- [ ] **Step 4: Run tests to verify pass**
  Run: `dotnet test --filter "SheetLayoutParserTests|SpreadsheetRepositoryTests"`
  Expected: PASS.

- [ ] **Step 5: Commit**
  Run: `git add -A && git commit -m "[Add]::sheet layout parser and dual Google Sheets/Drive xlsx repository"`

---

### Task 5: Antigravity Workspace Repository, Prompt Generator, Draft Validator, and Audit Log

**Files:**
- Create: `src/IflabGrader.Infrastructure/Workspace/AntigravityPromptWriter.cs`
- Create: `src/IflabGrader.Infrastructure/Workspace/GradeDraftValidator.cs`
- Create: `src/IflabGrader.Infrastructure/Workspace/GradingBatchRepository.cs`
- Create: `src/IflabGrader.Infrastructure/Workspace/AuditLogRepository.cs`
- Test: `tests/IflabGrader.Tests/Infrastructure/WorkspaceRepositoriesTests.cs`

**Interfaces:**
- Consumes: `AntigravitySettings`, `GradingSettings`, `IGradingBatchRepository`, `IAuditLogRepository`.
- Produces:
  - Generates `<WorkspaceRoot>/<ProjectName>/.agent/rules/iflab-grading.md` and `<WorkspaceRoot>/<ProjectName>/GRADING_PROMPT.md` rendered from `AntigravitySettings.PromptInstructions` + `GradingSettings` (`LatePenaltyPoints`, `PlagiarismScore`, `MinScoreAfterPenalty`, and `grades-draft.json` schema).
  - `GradeDraftValidator.Validate(BatchManifest manifest, GradeDraftFile draft, GradingSettings settings, bool allowNpmMismatch) -> ValidationResult`.
  - `AuditLogRepository` appending & querying `push-log.jsonl`.

- [ ] **Step 1: Write failing tests in `WorkspaceRepositoriesTests.cs`**
  Cover:
  - `SaveBatchAsync` + `EnsureWorkspacePromptsAsync` creates `batch-manifest.json`, `grades-draft.json`, `.agent/rules/iflab-grading.md`, and `GRADING_PROMPT.md` containing the configured `LatePenaltyPoints` and LA plagiarism score `1`.
  - `GradeDraftValidator` rejects scores outside `0–10`, rejects `NpmMismatchWarning` rows unless `mismatch_confirmed=true` or `allowNpmMismatch=true`, and rejects `plagiarism_flag=true` if `final_score != 1`.
  - `AuditLogRepository` persists entries to `push-log.jsonl` and returns `true` on `IsAlreadyPushedAsync`.

- [ ] **Step 2: Run tests to verify failure**
  Run: `dotnet test --filter WorkspaceRepositoriesTests`
  Expected: FAIL.

- [ ] **Step 3: Implement `AntigravityPromptWriter`, `GradeDraftValidator`, `GradingBatchRepository`, and `AuditLogRepository`**

- [ ] **Step 4: Run tests to verify pass**
  Run: `dotnet test --filter WorkspaceRepositoriesTests`
  Expected: PASS.

- [ ] **Step 5: Commit**
  Run: `git add -A && git commit -m "[Add]::Antigravity workspace generator, prompt writer, validator, and audit log"`

---

### Task 6: Application Services (`ScanService`, `FetchService`, `ReviewService`, `PushService`)

**Files:**
- Create: `src/IflabGrader.Application/Services/ScanService.cs`
- Create: `src/IflabGrader.Application/Services/FetchService.cs`
- Create: `src/IflabGrader.Application/Services/ReviewService.cs`
- Create: `src/IflabGrader.Application/Services/PushService.cs`
- Test: `tests/IflabGrader.Tests/Application/ApplicationServicesTests.cs`

**Interfaces:**
- Consumes: All 6 repository interfaces + all 6 Core rules.
- Produces: `ScanService.ScanAsync`, `FetchService.FetchAsync`, `ReviewService.ReviewAsync`, `PushService.PushAsync(PushOptions)`.

- [ ] **Step 1: Write failing tests in `ApplicationServicesTests.cs`**
  Cover:
  - **Review Focus #2**: `ScanService` handles `3IA19` pre-filled `0` cells correctly: `submitted=false && !has_moodle_grade && duedate_passed` -> `NeedsAutoZero`; `submitted=false && has_moodle_grade` -> `AlreadyGraded`; `has_moodle_grade && sheetEmpty` -> `SyncToSheetOnly`; `!has_moodle_grade && sheetNonZero` -> `ConflictSheetOnly`.
  - `FetchService` downloads only `NeedsAiGrading` PDFs + `soal/`, pre-populates `NeedsAutoZero` entries as `0` in `grades-draft.json`, and writes root Antigravity prompt/rules.
  - `PushService`: `--dry-run` (default `Apply=false`) calls zero write methods on `IMoodleGradingRepository` or `ISpreadsheetRepository`; `Apply=true` submits `0–10` to Moodle, updates Sheet cell, records `push-log.jsonl`, and skips already-pushed rows on re-run.

- [ ] **Step 2: Run tests to verify failure**
  Run: `dotnet test --filter ApplicationServicesTests`
  Expected: FAIL.

- [ ] **Step 3: Implement `ScanService`, `FetchService`, `ReviewService`, and `PushService`**
  Add clean, non-spammy NLog `ILogger<T>` step logs in each service.

- [ ] **Step 4: Run tests to verify pass**
  Run: `dotnet test --filter ApplicationServicesTests`
  Expected: PASS.

- [ ] **Step 5: Commit**
  Run: `git add -A && git commit -m "[Add]::application services for scan, fetch, review, and push workflows"`

---

### Task 7: CLI Commands (`scan`, `fetch`, `review`, `push`), DI Wiring, and End-to-End Verification

**Files:**
- Create: `src/IflabGrader.Cli/Program.cs`
- Create: `src/IflabGrader.Cli/Commands/ScanCommand.cs`
- Create: `src/IflabGrader.Cli/Commands/FetchCommand.cs`
- Create: `src/IflabGrader.Cli/Commands/ReviewCommand.cs`
- Create: `src/IflabGrader.Cli/Commands/PushCommand.cs`
- Create: `README.md`

**Interfaces:**
- Consumes: `ScanService`, `FetchService`, `ReviewService`, `PushService`, `AppSettings`, `nlog.config`.
- Produces: Runnable `iflab-grader` CLI with commands `scan`, `fetch`, `review`, `push [--apply] [--moodle-only] [--sheets-only] [--allow-npm-mismatch] [--force]`.

- [ ] **Step 1: Implement `Program.cs` (Host + NLog + DI + `System.CommandLine`) and all 4 command classes with `Spectre.Console` tables**

- [ ] **Step 2: Write `README.md` documenting setup (`appsettings.json`, Google OAuth Desktop credentials, NLog files, Antigravity grading workflow, and CLI commands)**

- [ ] **Step 3: Run full build, test suite, and CLI `--help` smoke check**
  Run: `dotnet build && dotnet test && dotnet run --project src/IflabGrader.Cli -- --help`
  Expected: 0 build errors, all xUnit tests PASS, CLI help lists `scan`, `fetch`, `review`, `push`.

- [ ] **Step 4: Commit**
  Run: `git add -A && git commit -m "[Add]::CLI commands, DI host wiring, and setup README"`
