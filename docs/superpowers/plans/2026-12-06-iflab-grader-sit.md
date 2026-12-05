# IFLab Grader CLI: System Integration Test (SIT) Scenarios

**Date:** 2026-12-06  
**Branch:** `feature/iflab-grader-cli`  
**Target Environment:** Live IFLab Moodle (`https://praktikum-iflab.gunadarma.ac.id`) + 5 Live Google Spreadsheets (3 native Sheets + 2 Drive `.xlsx`) + Local Workspace (`D:\IFLAB\GradingWorkspace\IFLab-Grading-Workspace`)

---

## Prasyarat SIT
- `src/IflabGrader.Cli/appsettings.json` terisi kredensial Moodle, `Assistant.Name = "Gede Oke"`, 5 URL spreadsheet, dan `WorkspaceRoot = "D:\IFLAB\GradingWorkspace"`.
- OAuth Desktop token sudah aktif di `src/IflabGrader.Cli/secrets/google-token-store`.
- Semua unit test lulus (`dotnet test`: `35/35`).

---

## Daftar Skenario SIT

### SIT-01: Live Multi-Spreadsheet & Moodle Scan (Read-Only)
- **Tujuan:** Memastikan deteksi otomatis 3 native Google Sheets + 2 Drive `.xlsx`, auto-match ke course Moodle, filter asisten `Gede Oke`, deteksi cyclic shift `LA`, deteksi NPM mismatch `3IA20`, dan NLog process + API as-is.
- **Perintah:**
  ```powershell
  dotnet run --no-build --project d:\Coding\REA\IflabGrader\src\IflabGrader.Cli -- scan
  ```
- **Ekspektasi Lulus:**
  - `5/5` spreadsheet terbaca (`0` warning), `28` batch terdeteksi.
  - Mahasiswa asisten lain (`Gede Putu`) tidak ikut masuk.
  - Target sel `LA` bergeser ke pertemuan berikutnya (`P1 LA -> P2/LA`, `P4 LA -> P1/LA` jika `UJIAN` ada).
  - `logs/app-YYYY-MM-DD.log` ringkas dan `logs/api-YYYY-MM-DD.log` merekam request & response API as-is.

### SIT-02: Live Fetch 1 Course & Meeting (`course 830`, Pertemuan 1) (Read-Only)
- **Tujuan:** Memastikan unduh PDF submission, `soal/intro.md`, generate `batch-manifest.json`, `grades-draft.json`, `.agent/rules/iflab-grading.md`, dan `GRADING_PROMPT.md` berjalan utuh.
- **Perintah:**
  ```powershell
  dotnet run --no-build --project d:\Coding\REA\IflabGrader\src\IflabGrader.Cli -- fetch --course 830 --meeting 1
  ```
- **Ekspektasi Lulus:**
  - Folder `D:\IFLAB\GradingWorkspace\IFLab-Grading-Workspace` memiliki `.agent/rules/iflab-grading.md` dan `GRADING_PROMPT.md` sesuai `Antigravity.PromptInstructions` di `appsettings.json`.
  - Batch `830_3IA20_P1_K` dan `830_3IA20_P1_LA` berisi PDF mahasiswa range `Gede Oke` saja.
  - Non-submitter melewati deadline otomatis `autoZero: true` dan `finalScore: 0`.
  - Baris NPM tertukar di `3IA20` tercatat `matchStatus: "NpmMismatchWarning"` dengan `sheetNpm` dan `moodleNpm` terpisah.

### SIT-03: Penilaian AI Lokal via Antigravity
- **Tujuan:** Memastikan project `IFLab-Grading-Workspace` dapat dinilai langsung di Antigravity sesuai aturan 1-10, penalti keterlambatan, dan deteksi plagiat ketat `LA`.
- **Langkah:** Buka `D:\IFLAB\GradingWorkspace\IFLab-Grading-Workspace` di Antigravity, jalankan prompt penilaian di `GRADING_PROMPT.md` untuk batch `830_3IA20_P1_K` dan `830_3IA20_P1_LA`.
- **Ekspektasi Lulus:**
  - Semua entry `NeedsAiGrading` terisi `rawScore`, `finalScore` (`1-10`), `feedback`, dan `reason`.
  - Entry `isLate: true` dikurangi `LatePenaltyPoints` (batas bawah `MinScoreAfterPenalty`).
  - Jika ada indikasi plagiat di `LA`, `plagiarismFlag: true`, `plagiarismPeers` terisi, dan `finalScore: 1`.
  - Field identitas (`userId`, `sheetNpm`, `moodleNpm`, `sheetRow`, `targetCellA1`) tidak berubah.

### SIT-04: Review & Safety Gate Validasi (Negative + Positive Test)
- **Tujuan:** Memastikan `review` menampilkan tabel informatif dan memblokir `push` jika ada mismatch NPM yang belum dikonfirmasi atau nilai tidak valid.
- **Perintah:**
  ```powershell
  dotnet run --no-build --project d:\Coding\REA\IflabGrader\src\IflabGrader.Cli -- review --batch 830_3IA20_P1_K
  ```
- **Ekspektasi Lulus:**
  - **Negative:** Saat `NpmMismatchWarning` masih `mismatchConfirmed: false`, `review` keluar dengan exit code `1` dan `push` menolak eksekusi.
  - **Positive:** Setelah diverifikasi manual (`mismatchConfirmed: true` di `grades-draft.json` atau `--allow-npm-mismatch`), `review` lulus dengan exit code `0`.

### SIT-05: Push Dry-Run (Zero-Mutation)
- **Tujuan:** Memastikan mode default `push` tidak mengubah data di Moodle maupun Google Sheets.
- **Perintah:**
  ```powershell
  dotnet run --no-build --project d:\Coding\REA\IflabGrader\src\IflabGrader.Cli -- push --batch 830_3IA20_P1_K --allow-npm-mismatch
  ```
- **Ekspektasi Lulus:**
  - Header menampilkan `Mode: DRY-RUN (SIMULASI)`.
  - Tabel menampilkan nilai `0-10` apa adanya (tidak dikali 10) dan koordinat sel spreadsheet target.
  - Tidak ada perubahan di Moodle, Google Sheet, maupun `push-log.jsonl`.

### SIT-06: Controlled Live Push (`--apply`) & Idempotency Test
- **Tujuan:** Memastikan push nyata berhasil ke Moodle (`mod_assign_submit_grading_form`) dan Drive `.xlsx` (`ClosedXML` upload) tanpa merusak kolom identitas atau formatting, serta aman saat dijalankan ulang.
- **Perintah:**
  ```powershell
  dotnet run --no-build --project d:\Coding\REA\IflabGrader\src\IflabGrader.Cli -- push --batch 830_3IA20_P1_K --apply --allow-npm-mismatch
  ```
- **Ekspektasi Lulus:**
  - Nilai `0-10` dan feedback muncul di Moodle `mod/assign/view.php?id=41552&action=grading`.
  - Sel target di `SBD - 3IA20 (PTA26/27).xlsx` terisi nilai `0-10`; kolom `NPM`/`NAMA` dan styling workbook tetap utuh.
  - `push-log.jsonl` mencatat setiap mahasiswa.
  - **Idempotency:** Menjalankan perintah yang sama kedua kalinya menghasilkan status `Skipped (already pushed)` tanpa request submit ulang di `logs/api-*.log`.

### SIT-07: Menu Interaktif & Auto Pipeline (1-Klik)
- **Tujuan:** Memastikan menu interaktif (tanpa argumen) dan opsi `1. AUTO` berjalan mulus di terminal Windows.
- **Perintah:**
  ```powershell
  dotnet run --no-build --project d:\Coding\REA\IflabGrader\src\IflabGrader.Cli
  ```
- **Ekspektasi Lulus:**
  - Navigasi panah atas/bawah + Enter berfungsi di semua 8 opsi menu.
  - Opsi `1. AUTO` menjalankan `Scan -> Fetch -> Pause tunggu Antigravity` dan berhenti bersih saat menekan `q`.
  - Opsi `7. Buka folder workspace Antigravity` membuka `D:\IFLAB\GradingWorkspace\IFLab-Grading-Workspace` di Windows Explorer.
