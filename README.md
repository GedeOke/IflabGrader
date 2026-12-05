# IFLab Grader CLI

CLI `.NET 10` untuk automasi penilaian praktikum IFLab Gunadarma (`praktikum-iflab.gunadarma.ac.id`) dan sinkronisasi nilai ke Google Sheets (native & Google Drive `.xlsx`), dengan penilaian PDF berbasis project lokal Antigravity.

## Arsitektur

Solusi menggunakan **Repository Pattern** dengan 4 project utama:
- `IflabGrader.Core`: model konfigurasi (`AppSettings`), entitas domain, interface repository, dan aturan bisnis murni (`ModuleClassifier`, `FinalMeetingDetector`, `CyclicLaShiftRule`, `LatePenaltyCalculator`, `DualKeyStudentMatcher`, `SmartCourseMatcher`).
- `IflabGrader.Infrastructure`: implementasi repository Moodle AJAX/HTML, dual adapter Google Sheets v4 + Google Drive `.xlsx` (`ClosedXML`), generator workspace & prompt Antigravity, audit log `push-log.jsonl`, serta `ApiLoggingDelegatingHandler` untuk NLog.
- `IflabGrader.Application`: orchestrator `ScanService`, `FetchService`, `ReviewService`, `PushService`.
- `IflabGrader.Cli`: antarmuka terminal (`System.CommandLine` + `Spectre.Console`) dan konfigurasi NLog.

## Persiapan Awal

1. Salin `src/IflabGrader.Cli/appsettings.example.json` menjadi `src/IflabGrader.Cli/appsettings.json`.
2. Isi `Moodle.Username` dan `Moodle.Password` (atau set environment variable `IFLAB__Moodle__Password`).
3. Sesuaikan `Assistant.Name`, `Antigravity.ProjectName`, `Antigravity.WorkspaceRoot`, `Antigravity.PromptInstructions`, `Grading.LatePenaltyPoints`, dan daftar `Spreadsheets`.
4. Simpan OAuth 2.0 Desktop Client JSON dari Google Cloud Console (dengan **Google Sheets API** dan **Google Drive API** aktif) ke path `Google.ClientSecretsPath` (default `secrets/google-oauth-client.json`).

## Alur Pemakaian

```powershell
# 1. Pindai spreadsheet & Moodle untuk melihat antrean tugas kosong pada range asisten
dotnet run --project src/IflabGrader.Cli -- scan

# 2. Unduh PDF submission + soal + generate folder project Antigravity & prompt penilaian
dotnet run --project src/IflabGrader.Cli -- fetch

# 3. Buka folder <WorkspaceRoot>/<ProjectName> di Antigravity dan jalankan penilaian sesuai GRADING_PROMPT.md

# 4. Validasi dan review tabel hasil penilaian lokal (cek nilai, telat, plagiat LA, dan mismatch NPM)
dotnet run --project src/IflabGrader.Cli -- review

# 5. Simulasi push (dry-run default, tidak mengubah data)
dotnet run --project src/IflabGrader.Cli -- push

# 6. Eksekusi push nyata ke Moodle dan spreadsheet
dotnet run --project src/IflabGrader.Cli -- push --apply
```

## Logging (NLog)

- `logs/app-YYYY-MM-DD.log`: log proses terstruktur dan ringkas untuk tiap tahap.
- `logs/api-YYYY-MM-DD.log`: log mentah (as-is) untuk setiap request dan response HTTP ke Moodle dan Google API.

Folder `logs/`, `secrets/`, dan `appsettings.json` dikecualikan di `.gitignore`.
