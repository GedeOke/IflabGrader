<p align="center">
  <img src="src/IflabGrader.Cli/Assets/logo.png" alt="IFLab Grader Logo" width="110" />
</p>

# IFLab Grader CLI

[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6?style=flat-square)](https://github.com/GedeOke/IflabGrader/releases)
[![Tests](https://img.shields.io/badge/xUnit-53%20passed-2EA44F?style=flat-square)](#build-from-source)
[![Release](https://img.shields.io/badge/Release-v1.6.2-0969DA?style=flat-square)](https://github.com/GedeOke/IflabGrader/releases/tag/v1.6.2)

A `.NET 10` CLI that automates lab assignment grading on the Gunadarma IFLab Moodle portal (`praktikum-iflab.gunadarma.ac.id`) and synchronizes grades to Google Sheets (both native Google Sheets and Google Drive-hosted `.xlsx` workbooks), powered by parallel local AI grading via Antigravity (`agy`).

> **First time using this tool?** Follow the step-by-step Indonesian onboarding guide in [SETUP.md](SETUP.md).

---

## Pipeline Overview

```mermaid
flowchart LR
    A["1. Scan<br/>Moodle + Sheets/XLSX"] --> B["2. Fetch<br/>PDFs + Prompts"]
    B --> C["3. Grade<br/>Parallel agy CLI + Auto-Retry"]
    C --> D["4. Review + Summary<br/>Validate & Report"]
    D --> E["5. Push<br/>Dry-Run -> Moodle + Sheet"]
    E --> F["6. Clean<br/>Archive Pushed Batches"]
```

---

## Key Capabilities

| Area | What It Does |
| :--- | :--- |
| **Assistant Range Filtering** | Reads merged `ASISTEN` and `KELAS` cells and selects only rows matching `Assistant.Name` (exact normalized match so similar names never collide). |
| **Dual Spreadsheet Adapter** | Auto-detects Google Drive `mimeType` to read and write both native Google Sheets (Sheets API v4) and Drive-hosted `.xlsx` files (Drive API v3 + ClosedXML) without altering formatting or identity columns. |
| **Semester-Agnostic Matching** | Prioritizes explicit `CourseIdOverride`, `CourseName`, and `Kelas` hints in `appsettings.json`, then falls back to auto-matching Drive titles, tab names, and sheet class tokens against active Moodle courses. Classifies `Activity`/`ACT`/`Keaktifan` and `Laporan Akhir`/`LA`, and detects final meeting `N` from Moodle's `Ujian` section. |
| **Cell Notes for Scores 0 and 1** | Automatically attaches a concise cell-anchored Note (native Google Sheets `Fields="note"`) or Excel Cell Comment (Drive `.xlsx` ClosedXML) on cells graded `0` (non-submission) or `1` (plagiarism/minimum score) without altering any existing cell values or formatting. |
| **Parallel Antigravity Runner** | Runs headless `agy.exe` per batch in parallel (`MaxConcurrency`, default `3`) with `--disable-slash-commands`, automatic model discovery via `agy models` (`low` for Activity, `medium` for Laporan Akhir, safe fallback to CLI default), live console progress, and automatic per-batch retry (`MaxRetries`, default `1`). Always reads full original `.pdf` submissions so code listing and output screenshots are graded accurately. |
| **Persistent Moodle Session** | Caches Moodle session cookies and `sesskey` to `secrets/moodle-session.json` so repeated runs skip login, with automatic re-login and retry when either AJAX or HTML endpoints expire. |
| **Safe by Default** | `push` and `clean` default to `--dry-run`. Every applied grade is recorded in `push-log.jsonl` (including `SyncToSheetOnly` and per-student Moodle commits) for idempotent re-runs with zero double submissions, and `CoreGradeDraftValidator` verifies LLM drafts against `batch-manifest.json` to prevent identity/cell tampering. |
| **Executive Summary & Quick Override** | `summary` renders categorized console tables (non-submitters, late submissions with duration, plagiarism cases with peers, and full un-truncated score reasons) and exports `GRADING_SUMMARY.md`. In `auto`, you can also apply quick interactive manual score overrides before push confirmation. |
| **Cross-Day LA Plagiarism Reference** | For `Laporan Akhir` batches, `fetch` also downloads previously graded student PDFs from the same assistant range into `submissions/reference/` so staggered submissions across different days are still cross-checked for plagiarism. |
| **Live Deadline Visibility** | `scan` displays `Tunggu DL` counts and highlighted upcoming `Deadline` timestamps across all configured courses. |
| **Backup Assistant Mode (`backup`)** | Standalone menu item and CLI subcommand to cover grading for another assistant on a specific spreadsheet, class/course, and meeting set (`2`, `1,2,3`, `1-3`) without modifying your `appsettings.json` or mixing with your own batches (`backup_<assistant>_*`). |
| **Workspace Archiving** | `clean` moves fully pushed batches from `batches/` to `archive/` so weekly workspaces stay uncluttered. |
| **Split NLog Observability** | Separates concise process logs (`logs/app-YYYY-MM-DD.log`) from verbatim HTTP API audit logs (`logs/api-YYYY-MM-DD.log`). |

---

## Built-in Grading Rules

| Rule | Behavior |
| :--- | :--- |
| **Score Scale** | Always `1-10` in both Moodle and spreadsheets. Existing Moodle grades in `SyncToSheetOnly` scaled to `100` are automatically normalized (`100 -> 10`). |
| **Non-Submissions** | Students with `submitted=false` receive `0` only after `duedate` passes (`autoZero: true`); before `duedate` they remain `AwaitingDeadline`. |
| **Late Submissions** | Deducts `Grading.LatePenaltyPoints` down to `Grading.MinScoreAfterPenalty`. |
| **LA Plagiarism Check** | Compares logic, code, and queries across students in the assistant's range for each `Laporan Akhir` batch. Flagged submissions receive `Grading.PlagiarismScore` (`1`) with peer NPMs recorded. |
| **Cyclic LA Column Shift** | `Activity` (`K`) for Meeting `k` writes to `Pk / K`. `Laporan Akhir` (`LA`) for Meeting `k < N` writes to `P(k+1) / LA`, and Meeting `N` wraps to `P1 / LA`. |
| **Dual-Key Student Verification** | Matches Moodle email NPM prefix and normalized student name. When a sheet NPM is shifted, name match binds the row with `NpmMismatchWarning` and blocks `push` until explicitly confirmed (`--allow-npm-mismatch`). |

---

## Solution Architecture

Built with the **Repository Pattern** across 4 source projects and 1 xUnit test project:

```text
IflabGrader.slnx
├── src/
│   ├── IflabGrader.Core/            # AppSettings, domain records, repository interfaces, pure business rules
│   ├── IflabGrader.Infrastructure/  # Moodle AJAX/HTML repos, Sheets + Drive .xlsx repos, NLog handler, Antigravity runner
│   ├── IflabGrader.Application/     # ScanService, FetchService, ReviewService, SummaryService, PushService, CleanService
│   └── IflabGrader.Cli/             # Spectre.Console interactive menu, System.CommandLine subcommands, DI host, nlog.config
└── tests/
    └── IflabGrader.Tests/           # 53 xUnit tests covering rules, parsers, backup mode, cell notes, course priority, session caching, anti-tamper validation, PJ intro captures, model auto-detection, summary report, reference PDFs, retry runner, clean service, and logging
```

---

## Prerequisites

1. **Windows x64** (`.NET 10 SDK` is only required if building from source; the release binary is self-contained).
2. **IFLab Moodle Account** with grader permissions.
3. **Google Cloud OAuth 2.0 Desktop Client JSON** (free one-time setup below).
4. **Antigravity CLI (`agy.exe`)** placed alongside `IflabGrader.Cli.exe` or on `PATH` for automated headless grading (optional; falls back to manual workspace mode if absent).

### One-Time Google OAuth Setup

1. Open [Google Cloud Console](https://console.cloud.google.com/) and create a project (e.g., `IFLabGrader`).
2. Under **APIs & Services > Library**, enable **Google Sheets API** and **Google Drive API**.
3. Under **Google Auth Platform > Audience** (or **OAuth consent screen**), choose **External**, add your Google account under **Test users**, and save.
4. Under **APIs & Services > Credentials > Create Credentials > OAuth client ID**, select **Desktop app**, create it, and download the JSON file into `secrets/google-oauth-client.json`.

---

## Quick Start

### Option A: Prebuilt Binary (No Build Required)

1. Download `IflabGrader-v1.6.2-win-x64.zip` from [GitHub Releases](https://github.com/GedeOke/IflabGrader/releases).
2. Extract to a folder such as `D:\IFLAB\IflabGrader\`:
   ```text
   D:\IFLAB\IflabGrader\
   ├── IflabGrader.Cli.exe
   ├── agy.exe                   # optional: Antigravity CLI for automated grading
   ├── appsettings.example.json
   ├── nlog.config
   └── README.md
   ```
3. Copy `appsettings.example.json` to `appsettings.json`, place your Google OAuth JSON inside `secrets\`, and fill in your credentials, `Assistant.Name`, workspace paths, and `Spreadsheets` URLs.
4. Run:
   ```powershell
   D:\IFLAB\IflabGrader\IflabGrader.Cli.exe
   ```
   On first run, a browser window opens once to authorize Google Sheets and Drive access and caches the token in `secrets\google-token-store`.

### Option B: Build from Source

```powershell
git clone https://github.com/GedeOke/IflabGrader.git
cd IflabGrader

# Build and run all 53 unit tests
dotnet build
dotnet test

# Run interactive menu from source
dotnet run --project src/IflabGrader.Cli

# Publish self-contained single-file win-x64 binary
dotnet publish src/IflabGrader.Cli/IflabGrader.Cli.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None -p:DebugSymbols=false -o "D:\IFLAB\IflabGrader"
```

---

## Command Reference

Run `IflabGrader.Cli.exe` with no arguments for the interactive menu, or invoke subcommands directly:

| Command | Description |
| :--- | :--- |
| `auto [--course ID] [--meeting N] [--allow-npm-mismatch]` | Full 1-click pipeline for your own configured classes: Scan -> Fetch -> Parallel Antigravity -> Review -> Summary -> Quick Override -> Push Dry-Run -> Confirm -> Push Apply. |
| `backup [--url URL] [--assistant NAME] [--kelas K] [--course-name C] [--meetings 1,2,3]` | Separate backup workflow to grade another assistant's pending students on a target spreadsheet and meetings without changing `appsettings.json`. |
| `scan [--course ID] [--meeting N]` | Inspects spreadsheets and Moodle to list pending grading work. |
| `fetch [--course ID] [--meeting N]` | Downloads PDF submissions, LA reference PDFs, assignment instructions, embedded PJ intro captures/images, and attachments into batch folders. |
| `review [--batch ID] [--allow-npm-mismatch]` | Validates `grades-draft.json` and displays scores, late flags, plagiarism flags, and NPM warnings. |
| `summary [--batch ID]` | Displays categorized grading summary (non-submitters, late submissions, plagiarism cases, scores & full reasons) in CLI and writes `GRADING_SUMMARY.md`. |
| `push [--batch ID] [--apply] [--allow-npm-mismatch]` | Simulates (default) or submits grades to Moodle and Google Sheets/Drive `.xlsx`. |
| `clean [--apply] [--all]` | Previews (default) or moves fully pushed batches from `batches/` into `archive/`. |

```powershell
# Full 1-click run for one course
IflabGrader.Cli.exe auto --course 830

# Review and apply grades for a specific batch
IflabGrader.Cli.exe review --batch 830_3IA20_P1_K --allow-npm-mismatch
IflabGrader.Cli.exe push --batch 830_3IA20_P1_K --apply --allow-npm-mismatch

# Show categorized grading summary in CLI + write GRADING_SUMMARY.md
IflabGrader.Cli.exe summary
IflabGrader.Cli.exe summary --batch 830_3IA20_P1_K

# Cover grading for another assistant on specific meetings (separate from main auto)
IflabGrader.Cli.exe backup --url "https://docs.google.com/spreadsheets/d/..." --assistant "Budi Santoso" --kelas "3IA20" --course-name "SBD 1 | 3IA20" --meetings "2,3"

# Archive already-pushed batches
IflabGrader.Cli.exe clean
IflabGrader.Cli.exe clean --apply
```

---

## Key Antigravity Configuration (`appsettings.json`)

| Key | Default | Purpose |
| :--- | :--- | :--- |
| `Antigravity.CliCommand` | `agy` | Path or command name of Antigravity CLI. |
| `Antigravity.Model` | `auto` | Auto-detects active models via `agy models` (`*-low` for `*_K`, `*-medium` for `*_LA`), or specify an explicit model ID. |
| `Antigravity.ActivityEffort` | `low` | Reasoning effort passed to `--effort` for `*_K` batches. |
| `Antigravity.LaporanAkhirEffort` | `medium` | Reasoning effort passed to `--effort` for `*_LA` batches. |
| `Antigravity.MaxConcurrency` | `3` | Maximum parallel `agy` worker processes. |
| `Antigravity.MaxRetries` | `1` | Automatic retries per batch on non-zero exit, timeout, or unfinished draft entries. |
| `Antigravity.TimeoutMinutes` | `15` | Per-batch execution timeout. |

---

## Logging and Security

- `logs/app-YYYY-MM-DD.log`: structured, concise application lifecycle logs.
- `logs/api-YYYY-MM-DD.log`: raw HTTP request and response audit logs (binary PDF/XLSX payloads are logged as byte-length metadata).
- `push-log.jsonl`: append-only audit ledger in the workspace root preventing duplicate submissions.
- `.gitignore` excludes `appsettings.json`, `secrets/`, `logs/`, and `push-log.jsonl` so credentials never enter Git history.
