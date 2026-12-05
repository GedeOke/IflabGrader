# IFLab Grader CLI — Architecture & Design Specification

**Date:** 2026-12-06  
**Project Folder:** `d:\Coding\REA\IflabGrader`  
**Repository:** `GedeOke/IflabGrader` (private)  
**Runtime:** .NET 10 (`net10.0`)  
**Target Portal:** `https://praktikum-iflab.gunadarma.ac.id` (Moodle 4.x)  
**Target Spreadsheets:** Google Sheets (native) & Google Drive-hosted `.xlsx`

---

## 1. Intent & Why

Teaching assistants at IFLab Gunadarma grade weekly **Activity (`K`)** and **Laporan Akhir (`LA`)** PDF submissions for assigned subsets of students across multiple classes and courses each semester. Manually downloading PDFs, cross-checking for copied logic across students, entering grades in Moodle, and mirroring those grades into shared Google Sheets (with shifted `LA` columns) is slow and error-prone.

This project builds a modern **.NET 10 CLI (`iflab-grader`)** paired with a **local Antigravity grading workspace**:
- The CLI handles all deterministic I/O using a clean **Repository Pattern**: Moodle authentication, smart auto-detection across changing semesters/classes/courses, Google Sheets & Drive `.xlsx` reading/writing, student range filtering by assistant name, PDF downloading, late-submission & non-submission handling, and safe idempotent grade pushing.
- **Antigravity** (using the user's existing Gemini AI Pro subscription, with zero extra API billing) performs objective 1–10 grading and strict cross-student plagiarism detection inside a CLI-generated local project folder containing auto-generated grading rules and prompts.

---

## 2. Goals, Non-Goals, and Anti-Goals

### Goals
- **Semester-agnostic auto-detection**: All credentials, API URLs/paths, assistant name, spreadsheet URLs, and grading rules live in `appsettings.json`. Every semester, updating the config lets the CLI auto-detect course mappings, module names, meeting counts, and student blocks.
- **Strict assistant-scope filtering**: Only fetch, grade, and push students belonging to the configured `Assistant.Name` (e.g., `"Gede Oke"`), never touching other assistants' students (e.g., `"Gede Putu"`).
- **Exact domain rules**:
  - Score scale is always **1–10** in both Moodle and Google Sheets (no x10 scaling even if Moodle's `max_grade` is `100`).
  - Non-submitters (`submitted=false`) automatically receive **`0`** after Moodle's `duedate` has passed (bypassing AI grading).
  - Late submissions are graded objectively 1–10 by AI, then reduced by configurable `LatePenaltyPoints` (floored at configurable `MinScoreAfterPenalty`, default `1`).
  - **Strict `LA` plagiarism rule**: If identical logic or plagiarism is detected among students within the assistant's assigned range for an `LA` batch, offending submissions receive **`1`** and record `plagiarism_peers`.
  - **Cyclic `LA` column shift in spreadsheets**:
    - `Activity (K)` for Meeting `k` maps to column `K` of `PERTEMUAN k`.
    - `LA` for Meeting `k` (`k < N`) maps to column `LA` of `PERTEMUAN k+1`.
    - `LA` for the final meeting `N` wraps around to column `LA` of `PERTEMUAN 1`, where `N` is verified from Moodle (the last meeting section before the `Ujian` section, e.g., `4`, with optional `TotalMeetingsOverride` in config).
  - **Incremental / idempotent polling**: Check periodically per meeting; if `LA` or `K` is still ungraded, include it; if already graded, skip it.
- **Dual-sink synchronization**: Push approved grades to Moodle (`mod_assign_submit_grading_form`) and then to the corresponding Google Sheet / Drive `.xlsx` cell, with `--dry-run` enabled by default.
- **Zero-friction Antigravity grading**: Generate a ready-to-open local project workspace (named via `Antigravity.ProjectName` in `appsettings.json`) with `.agent/rules/iflab-grading.md`, `GRADING_PROMPT.md` (rendered from `Antigravity.PromptInstructions` in `appsettings.json`), `batch-manifest.json`, `soal/`, downloaded PDFs, and `grades-draft.json` template.
- **Structured NLog observability**:
  - Detailed, non-spammy process logs (`logs/app-${shortdate}.log`) for every command/step/decision.
  - Dedicated **as-is** API request & response log (`logs/api-${shortdate}.log`) capturing exact HTTP method, URL, status code, elapsed ms, raw request body, and raw response body for every Moodle & Google API call via a delegating HTTP handler.
- **Zero hardcoded API URLs**: Every base URL and endpoint path is configured in `appsettings.json`.

### Non-Goals
- Grading `TP`, `LP` (quizzes), or `Ujian` modules.
- Scraping `gemini.google.com` or bypassing Google/Moodle authentication controls.
- Unattended auto-pushing of AI-generated grades without a human review gate.

### Anti-Goals (Failure Conditions Even If Code Runs)
- Writing a grade to the wrong student due to corrupted/shifted NPMs in a spreadsheet (verified real issue in `3IA20` sheet).
- Confusing two assistants with similar names (`Gede Oke` vs `Gede Putu`).
- Overwriting an already-graded cell or double-submitting grades.
- Submitting grades to Moodle without an explicit `--apply` flag.
- Committing `appsettings.json`, `secrets/`, or `logs/` (which contain credentials and raw API payloads) to Git.

---

## 3. Verified Platform Facts & Constraints

All facts below were verified read-only via REA and live inspection against `praktikum-iflab.gunadarma.ac.id` and the 5 real Google Sheets:

### Moodle (IFLab)
- **Authentication**: `GET {LoginPath}` (extract `logintoken`) -> `POST {LoginPath}` -> session cookie `MoodleSession` + `sesskey` from dashboard HTML.
- **Active RPCs (`POST {AjaxServicePath}?sesskey=<sesskey>&info=<method>`)**:
  - `core_course_get_enrolled_courses_by_timeline_classification` (paginated via `offset`/`limit`)
  - `core_courseformat_get_state` (returns `section[]` and `cm[]` with `cmid`, `module`, `name`, `sectionnumber`, `visible`)
  - `mod_assign_list_participants` (requires `assignid`, not `cmid`)
  - `mod_assign_get_participant` (returns `submitted`, `requiregrading`, `user.fullname`, `user.email`, submission timestamps/status)
  - `core_get_fragment` (`component: "mod_assign"`, `callback: "gradingpanel"`, `contextid`, `userid`) — returns live HTML form with hidden inputs & `max_grade`.
  - `mod_assign_submit_grading_form` — verified from `/lib/requirejs.php/-1/mod_assign/grading_panel.js`:
    - Args: `{ assignmentid, userid, jsonformdata: JSON.stringify(urlEncodedForm) }` (double-encoded JSON string).
    - Success when response is `[]` (empty array).
    - Safe construction: fetch `core_get_fragment` (`gradingpanel`) first for `userid`, parse all hidden inputs (`id`, `rownum`, `useridlistid`, `attemptnumber`, `ajax`, `userid`, `action`, `sesskey`, `_qf__mod_assign_grade_form_<userid>`, `assignfeedbackcomments_editor[itemid]`, `assignfeedbackcomments_editor[format]`, `assignfeedback_editpdf_haschanges`, `editpdf_source_userid`), override `grade`, `assignfeedbackcomments_editor[text]`, and `sendstudentnotifications`, serialize to `application/x-www-form-urlencoded`, then JSON-stringify into `jsonformdata`.
- **Disabled RPCs (`servicenotavailable`)**: `mod_assign_get_assignments`, `mod_assign_save_grade`, `core_course_get_contents`, etc. Therefore `assignid` and `contextid` are parsed from `GET {AssignViewPath}?id=<cmid>&action=grader`, and PDF submission links + `intro` / `introattachment` files + late status + existing grades are parsed from `action=grading` and `view.php?id=<cmid>`.
- **Moodle Groups**: `groups=False` on all 10 active courses. Assistant partitioning exists exclusively in the spreadsheets.
- **Student Identity**: `user.username` is empty in `mod_assign_get_participant`; student NPM is the prefix of `user.email` (e.g., `50424436@ti.lab.gunadarma.ac.id` -> `50424436`).
- **Module Naming Variations** (observed across all 10 active courses):
  - `Activity (K)`: `Activity 1`, `Activity Pert 1`, `Activity Pertemuan 1 | <Topic>`, `ACT 1`, `ACT Pert 1`, `Keaktifan Pertemuan 1` -> regex `(?i)\b(activity|act|keaktifan)\b`.
  - `Laporan Akhir (LA)`: `Laporan Akhir 1`, `Laporan Akhir Pert 2`, `Laporan Akhir Pertemuan 1 | <Topic>`, `LA 1`, `LA Pert 1`, `LA Pertemuan 1` -> regex `(?i)\b(laporan\s*akhir|la)\b`.
  - `Ujian`: `UJIAN`, `Soal Ujian`, `Ujian PAA`, `Ujian Jaringan Komputer` -> regex `(?i)\bujian\b` (excluded from K/LA; serves as final-meeting boundary marker).
- **Submission Format**: `100% .pdf` (`has_onlinetext=False`), `rubric=False` across all 10 active courses.

### Google Spreadsheets
- **Two file types in the 5 provided URLs**:
  - 3 native Google Sheets (44-char ID) -> read/write via **Google Sheets API v4** (`gid` resolved to exact tab title via spreadsheet metadata).
  - 2 Google Drive-hosted `.xlsx` files (33-char ID, `rtpof=true&sd=true`) -> Google Sheets API v4 fails with `FAILED_PRECONDITION`. Must download via **Google Drive API v3**, edit preserving formatting with **ClosedXML**, and re-upload via Drive API v3 `Files.Update`.
  - Because ClosedXML cannot resolve Google Viewer `gid` integers on multi-tab `.xlsx` files, `SpreadsheetEntry` supports an optional `TabName` (auto-selected if single-tab, matched by `KELAS`/course name if multi-tab, or explicit via `TabName`).
  - Each `SpreadsheetEntry` maps 1:1 to a `(SpreadsheetTab, MoodleCourse)` pair.
  - Adapter auto-detects file type via Drive `Files.Get(fields="id,name,mimeType")`.
- **Universal 2-row header**:
  - Row 1: `No, ASISTEN, NAMA, KELAS, NPM, PERTEMUAN 1,,,, PERTEMUAN 2,,,, ..., Ujian`
  - Row 2: `,,,,, TP, LP, LA, K, TP, LP, LA, K, ...`
- **Merged cell carry-down**: `ASISTEN` (and `KELAS` in `3IA19`) is only populated on the first row of each block; parser must forward-fill until the next non-empty value.
- **Trailing tables**: Rows after the sequential `No` (`1..M`) student list contain secondary summary/attendance tables (`300+` rows). Parser must stop at the end of the main student table.
- **Empty vs `0` cells**: Some sheets (`3IA19`) pre-fill ungraded `LA`/`K` cells with `0`. Determining "needs grading" combines spreadsheet state with Moodle's actual graded state (`has_moodle_grade`).
- **Corrupted/shifted NPMs**: Verified in `3IA20` (`sheet5`). Matching uses **Dual-Key Verification (NPM + Normalized Name)**:
  - Both match -> `Verified`.
  - Name matches Moodle Student A while Sheet NPM disagrees (or points to Student B) -> bind to Student A (Name wins) with status `NpmMismatchWarning`, recording both `sheet_npm` and `moodle_npm`.
  - NPM matches while Name disagrees -> bind with status `NameMismatchWarning`.
  - Neither matches -> `Unmatched` (blocked from push).
  - `push` NEVER modifies identity columns (`NPM`, `NAMA`, `ASISTEN`, `KELAS`); mismatch rows require `"mismatch_confirmed": true` in `grades-draft.json` or `--allow-npm-mismatch`.
- **Course identification**: Combines **Google Drive file title + sheet tab name (`gid`) + `KELAS` column** against Moodle `fullname`/`shortname`, with optional `CourseIdOverride`.

---

## 4. Architecture & Repository Pattern

### Solution Layout (`d:\Coding\REA\IflabGrader`)
```text
IflabGrader.sln
├── .gitignore
├── docs/superpowers/
│   ├── specs/2026-12-06-iflab-grader-design.md
│   └── plans/2026-12-06-iflab-grader-plan.md
├── src/
│   ├── IflabGrader.Core/
│   │   ├── Config/            # AppSettings, MoodleSettings, MoodleEndpoints, GoogleSettings, GoogleEndpoints, AntigravitySettings, GradingSettings, SpreadsheetEntry
│   │   ├── Domain/            # CourseInfo, AssignmentInfo, ParticipantInfo, StudentSheetRow, GradingBatch, GradeDraft, PushAuditEntry, MatchStatus
│   │   ├── Repositories/      # Interfaces: IMoodleCourseRepository, IMoodleAssignmentRepository, IMoodleGradingRepository, ISpreadsheetRepository, IGradingBatchRepository, IAuditLogRepository
│   │   └── Rules/             # ModuleClassifier, FinalMeetingDetector, CyclicLaShiftRule, LatePenaltyCalculator, DualKeyStudentMatcher, SmartCourseMatcher
│   ├── IflabGrader.Infrastructure/
│   │   ├── Logging/           # ApiLoggingDelegatingHandler (as-is API request/response logger to NLog "ApiLogger")
│   │   ├── Moodle/            # MoodleSessionManager, MoodleRpcClient, MoodleHtmlParser, MoodleCourseRepository, MoodleAssignmentRepository, MoodleGradingRepository
│   │   ├── Sheets/            # GoogleAuthProvider, GoogleSheetsClient, GoogleDriveXlsxClient, SheetLayoutParser, SpreadsheetRepository
│   │   └── Workspace/         # AntigravityPromptWriter, GradeDraftValidator, GradingBatchRepository, AuditLogRepository
│   ├── IflabGrader.Application/
│   │   └── Services/          # ScanService, FetchService, ReviewService, PushService
│   └── IflabGrader.Cli/
│       ├── Program.cs         # HostBuilder + NLog + DI + System.CommandLine + Spectre.Console
│       ├── Commands/          # ScanCommand, FetchCommand, ReviewCommand, PushCommand
│       ├── nlog.config        # Dual targets: app log (structured, concise) + api log (as-is HTTP request/response)
│       └── appsettings.example.json
└── tests/
    └── IflabGrader.Tests/     # xUnit tests covering Rules, Parsers, Repositories (with mock HTTP/FS), and Application Services
```

### Repository Interfaces (`IflabGrader.Core/Repositories`)
- `IMoodleCourseRepository`: `GetEnrolledCoursesAsync`, `GetCourseStateAsync`
- `IMoodleAssignmentRepository`: `GetAssignmentMetadataAsync`, `GetParticipantsAsync`, `GetGradingTableSnapshotAsync`, `DownloadFileAsync`
- `IMoodleGradingRepository`: `GetGradingPanelFormAsync`, `SubmitGradeAsync`
- `ISpreadsheetRepository`: `ReadSheetAsync`, `UpdateGradeCellsAsync` (transparently routes native Google Sheets vs Drive `.xlsx`)
- `IGradingBatchRepository`: `SaveBatchAsync`, `LoadBatchManifestAsync`, `LoadGradeDraftAsync`, `ListBatchesAsync`, `EnsureWorkspacePromptsAsync`
- `IAuditLogRepository`: `IsAlreadyPushedAsync`, `AppendAsync`

### NLog Configuration & API Logging Policy
- **Process Logger (`ILogger<T>`)** -> writes to `logs/app-${shortdate}.log` + clean console summary (warnings/errors only on console so `Spectre.Console` tables stay crisp; detailed `Info`/`Debug` milestones in file). Never dumps raw HTML or binary PDF bytes.
- **API Logger (`LogManager.GetLogger("ApiLogger")`)** -> writes to `logs/api-${shortdate}.log` via `ApiLoggingDelegatingHandler` attached to both Moodle `HttpClient` and Google API `HttpClientFactory`:
  - Logs **as-is** per request: `[REQ #{id}] {Method} {Uri} | Body: {rawRequestBody}` (for binary uploads/downloads like PDF/xlsx, logs `<binary bytes={len} content-type={ct}>` so log files stay readable text while all JSON/form/text API bodies are logged verbatim as-is).
  - Logs **as-is** per response: `[RES #{id}] {StatusCode} ({ElapsedMs}ms) {Uri} | Body: {rawResponseBody}` (again, verbatim as-is for JSON/text API responses; `<binary bytes={len}>` for PDF/xlsx downloads).

### Configuration (`appsettings.example.json`)
```json
{
  "Moodle": {
    "BaseUrl": "https://praktikum-iflab.gunadarma.ac.id",
    "Username": "50421544",
    "Password": "",
    "Endpoints": {
      "LoginPath": "/login/index.php",
      "AjaxServicePath": "/lib/ajax/service.php",
      "AssignViewPath": "/mod/assign/view.php",
      "PluginFilePath": "/pluginfile.php"
    }
  },
  "Assistant": {
    "Name": "Gede Oke"
  },
  "Google": {
    "AuthMode": "OAuthDesktop",
    "ClientSecretsPath": "secrets/google-oauth-client.json",
    "TokenStorePath": "secrets/google-token-store",
    "Endpoints": {
      "SheetsApiBaseUrl": "https://sheets.googleapis.com/",
      "DriveApiBaseUrl": "https://www.googleapis.com/drive/v3/"
    }
  },
  "Antigravity": {
    "ProjectName": "IFLab-Grading-Workspace",
    "WorkspaceRoot": "D:\\GradingWorkspace",
    "PromptInstructions": "Nilai setiap submission PDF secara objektif pada skala 1-10 berdasarkan soal dan materi. Khusus Laporan Akhir (LA), periksa ketat kesamaan logika/kode/query antar mahasiswa dalam batch ini: jika terindikasi plagiat atau logika identik, beri nilai 1 dan catat NPM pasangan plagiat di plagiarism_peers. Untuk pengumpulan terlambat (is_late=true), kurangi nilai sesuai late_penalty_points dengan batas bawah min_score_after_penalty. Tulis hasil ke grades-draft.json tanpa mengubah userid, npm, atau sheet_row."
  },
  "Grading": {
    "MinScore": 1,
    "MaxScore": 10,
    "NonSubmissionScore": 0,
    "PlagiarismScore": 1,
    "LatePenaltyPoints": 1,
    "MinScoreAfterPenalty": 1,
    "SendStudentNotifications": false
  },
  "Spreadsheets": [
    {
      "Url": "https://docs.google.com/spreadsheets/d/1lBR2AlbbgCF9Asg4TOsTNz5p-60AdCxde2J-WbqYNFI/edit?gid=2065771122",
      "TabName": null,
      "CourseIdOverride": null,
      "TotalMeetingsOverride": null
    }
  ]
}
```

---

## 5. Core Robot Logic & Data Flow

1. **`scan`**: Reads spreadsheets (auto-detect native Sheet vs Drive `.xlsx`), filters `Assistant.Name` block, matches Moodle courses, detects final meeting `N` via `Ujian` section, applies `CyclicLaShiftRule`, matches students via `DualKeyStudentMatcher`, classifies each student into `NeedsAiGrading`, `NeedsAutoZero` (only when `duedate` passed), `AwaitingDeadline`, `SyncToSheetOnly`, `ConflictSheetOnly`, or `AlreadyGraded`.
2. **`fetch`**: Creates batch folders under `<WorkspaceRoot>/batches/`, downloads `soal/intro.md` + `introattachments` + submitted PDFs, generates `batch-manifest.json`, pre-populated `grades-draft.json`, and root Antigravity files (`.agent/rules/iflab-grading.md` + `GRADING_PROMPT.md`).
3. **Antigravity Local Grading**: User opens `<WorkspaceRoot>` in Antigravity and runs `"nilai semua batch pending"`. Antigravity grades 1–10 objectively, enforces strict cross-student `LA` plagiarism -> score `1`, applies `LatePenaltyPoints`, and writes `grades-draft.json`.
4. **`review` & `push`**: `review` validates and prints a color-coded table; `push` defaults to `--dry-run` and with `--apply` submits `0–10` to Moodle (`mod_assign_submit_grading_form`), updates the exact spreadsheet cell, and records every operation in `push-log.jsonl`.
