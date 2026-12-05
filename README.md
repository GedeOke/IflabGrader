# IFLab Grader CLI

CLI `.NET 10` untuk mengotomatisasi penilaian praktikum di portal Moodle IFLab Gunadarma (`praktikum-iflab.gunadarma.ac.id`) dan menyinkronkan nilai ke Google Sheets (native Google Sheets maupun file `.xlsx` di Google Drive), dipadukan dengan penilaian PDF lokal lewat Antigravity.

## Masalah yang Diselesaikan

Asisten praktikum harus memeriksa puluhan PDF Activity (`K`) dan Laporan Akhir (`LA`) setiap minggu untuk sebagian mahasiswa sesuai pembagian asisten, mengecek plagiat antar mahasiswa, mengisi nilai satu per satu di Moodle, lalu menyalinnya ke Google Sheets dengan kolom `LA` yang bergeser antar pertemuan.

`iflab-grader` menangani seluruh alur I/O tersebut secara terstruktur:
- **Filter asisten otomatis**: membaca merged cell kolom `ASISTEN` dan `KELAS` di spreadsheet, lalu hanya mengambil baris mahasiswa milik nama asisten yang dikonfigurasi di `appsettings.json` (pencocokan eksak, sehingga nama mirip seperti `Gede Oke` dan `Gede Putu` tidak tertukar).
- **Adapter spreadsheet ganda**: mendeteksi otomatis `mimeType` Google Drive untuk membaca dan menulis baik native Google Sheets (Sheets API v4) maupun file `.xlsx` yang di-host di Google Drive (Drive API v3 + ClosedXML) tanpa merusak formatting dan kolom identitas.
- **Deteksi otomatis lintas semester**: mencocokkan judul file Drive, nama tab, dan kelas ke course Moodle aktif, mengenali variasi nama modul (`Activity`, `ACT`, `Keaktifan`, `Laporan Akhir`, `LA`), serta mendeteksi pertemuan akhir `N` berdasarkan posisi section `Ujian` di Moodle.
- **Aturan penilaian terpasang**:
  - Skala nilai konsisten `1-10` di Moodle dan spreadsheet.
  - Mahasiswa yang tidak mengumpulkan setelah `duedate` lewat otomatis bernilai `0` (tidak pernah memberi `0` sebelum deadline).
  - Pengumpulan terlambat otomatis dikurangi `LatePenaltyPoints` dari `appsettings.json`.
  - Laporan Akhir (`LA`) memeriksa kesamaan logika/query lintas mahasiswa dalam range asisten; jika terindikasi plagiat, nilai ditetapkan `1` dan NPM pasangan dicatat.
  - Pergeseran siklis kolom `LA` di spreadsheet: `LA` Pertemuan `k` masuk ke kolom `LA` Pertemuan `k+1`, dan `LA` Pertemuan akhir `N` masuk ke kolom `LA` Pertemuan `1`.
- **Dual-Key Verification (NPM + Nama)**: menangkap kasus NPM bergeser/tertukar di spreadsheet (menandai `NpmMismatchWarning` dan memblokir `push` sampai dikonfirmasi).
- **Mode aman default**: `push` selalu berjalan dalam `--dry-run` kecuali `--apply` diberikan, dan mencatat setiap transaksi ke `push-log.jsonl` agar idempotent (tidak pernah double-submit).
- **Hybrid Antigravity Runner**: mendukung pemanggilan otomatis via Antigravity CLI (`agy`), `ConversationService` HTTP+JSON lokal, atau fallback jeda manual dengan hasil JSON (`grades-draft.json`).
- **Observabilitas NLog**: memisahkan log proses ringkas (`logs/app-YYYY-MM-DD.log`) dan log request/response HTTP mentah as-is (`logs/api-YYYY-MM-DD.log`).

## Arsitektur Solusi

Solusi menggunakan **Repository Pattern** dengan 4 project utama:

```text
IflabGrader.slnx
├── src/
│   ├── IflabGrader.Core/            # Config (AppSettings), entitas domain, interface repository, aturan bisnis murni
│   ├── IflabGrader.Infrastructure/  # Moodle AJAX/HTML repos, Google Sheets + Drive .xlsx repo, NLog API logger, Antigravity workspace & runner
│   ├── IflabGrader.Application/     # Orchestrator ScanService, FetchService, ReviewService, PushService
│   └── IflabGrader.Cli/             # Menu interaktif Spectre.Console, System.CommandLine, DI host, nlog.config
└── tests/
    └── IflabGrader.Tests/           # 37 unit test xUnit untuk aturan domain, parser, logger, dan service
```

---

## Prasyarat

1. **Windows x64** dengan **.NET 10 Runtime / SDK** ([Download .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) atau `winget install Microsoft.DotNet.SDK.10`).
2. **Akun Moodle IFLab** dengan akses penilai (`grader`).
3. **Google Cloud OAuth 2.0 Desktop Client JSON** (gratis, dibuat sekali saja, panduan di bawah).

---

## Persiapan OAuth 2.0 Desktop Google (Sekali Saja)

1. Buka [Google Cloud Console](https://console.cloud.google.com/) dan buat project baru (misal `IFLabGrader`).
2. Masuk ke **APIs & Services > Library**, lalu aktifkan dua API berikut:
   - **Google Sheets API**
   - **Google Drive API**
3. Masuk ke **Google Auth Platform > Audience** (atau **OAuth consent screen**):
   - Pilih tipe **External**, isi App name `IFLabGrader` dan email kamu.
   - Di bagian **Test users**, klik **+ Add users**, masukkan email Google yang punya akses edit ke spreadsheet praktikum, lalu **Save**.
4. Masuk ke **APIs & Services > Credentials > + Create Credentials > OAuth client ID**:
   - Pilih Application type **Desktop app**, klik **Create**, lalu klik **Download JSON**.
5. Simpan file JSON tersebut ke folder `secrets/` (misal `secrets/google-oauth-client.json`).

---

## Jalur A: Install & Jalankan Langsung Binary CLI (Tanpa Build)

Cocok jika kamu hanya ingin langsung memakai robot CLI.

1. Buka halaman **Releases** di repositori GitHub ini, lalu unduh `IflabGrader-v1.0.0-win-x64.zip`.
2. Ekstrak ke folder pilihanmu, misalnya `D:\IFLAB\IflabGrader\`. Struktur foldernya:
   ```text
   D:\IFLAB\IflabGrader\
   ├── IflabGrader.Cli.exe
   ├── appsettings.example.json
   ├── nlog.config
   └── README.md
   ```
3. Salin `appsettings.example.json` menjadi `appsettings.json` di folder yang sama dengan `IflabGrader.Cli.exe`.
4. Buat folder `secrets\` di samping `IflabGrader.Cli.exe` dan taruh file OAuth JSON Google di dalamnya.
5. Edit `appsettings.json`:
   - `Moodle.Username` dan `Moodle.Password` (atau gunakan environment variable `IFLAB__Moodle__Password`).
   - `Assistant.Name`: nama asisten persis seperti di kolom `ASISTEN` spreadsheet (misal `"Gede Oke"`).
   - `Google.ClientSecretsPath`: path lengkap ke file OAuth JSON di folder `secrets\`.
   - `Google.TokenStorePath`: path folder penyimpanan token (misal `D:\IFLAB\IflabGrader\secrets\google-token-store`).
   - `Antigravity.WorkspaceRoot` & `Antigravity.ProjectName`: lokasi folder project penilaian lokal (misal `D:\IFLAB\GradingWorkspace`).
   - `Antigravity.PromptInstructions`: instruksi penilaian untuk AI.
   - `Grading.LatePenaltyPoints`: jumlah pengurangan poin untuk pengumpulan terlambat.
   - `Spreadsheets`: daftar URL spreadsheet semester berjalan.
6. Jalankan CLI:
   ```powershell
   D:\IFLAB\IflabGrader\IflabGrader.Cli.exe
   ```
   Pada pemakaian pertama, browser akan terbuka sekali untuk menyetujui izin Google Sheets & Drive (jika muncul peringatan unverified app, klik **Continue** lalu **Allow**). Setelah itu token tersimpan otomatis di `secrets\google-token-store`.

---

## Jalur B: Setup dari Source Code (Pengembangan)

Cocok jika kamu ingin memodifikasi aturan, menjalankan unit test, atau mem-publish ulang binary.

1. Clone repositori:
   ```powershell
   git clone https://github.com/GedeOke/IflabGrader.git
   cd IflabGrader
   ```
2. Pastikan .NET 10 SDK terpasang:
   ```powershell
   dotnet --list-sdks
   ```
3. Jalankan build dan seluruh unit test (`37` test):
   ```powershell
   dotnet build
   dotnet test
   ```
4. Siapkan konfigurasi lokal (file ini sudah dikecualikan di `.gitignore`):
   - Salin `src/IflabGrader.Cli/appsettings.example.json` menjadi `src/IflabGrader.Cli/appsettings.json`.
   - Buat folder `src/IflabGrader.Cli/secrets/` dan masukkan file OAuth JSON Google.
   - Sesuaikan kredensial, `Assistant.Name`, path `secrets`, dan daftar `Spreadsheets` di `appsettings.json`.
5. Jalankan dari source:
   ```powershell
   # Mode menu interaktif
   dotnet run --project src/IflabGrader.Cli

   # Atau panggil subcommand langsung
   dotnet run --project src/IflabGrader.Cli -- scan
   ```
6. Publish ulang Release single-file (`win-x64`):
   ```powershell
   dotnet publish src/IflabGrader.Cli/IflabGrader.Cli.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o "D:\IFLAB\IflabGrader"
   ```

---

## Cara Pakai Harian

### Mode Menu Interaktif (Tanpa Argumen)

Jalankan `IflabGrader.Cli.exe` tanpa argumen untuk membuka menu navigasi panah atas/bawah:

1. **AUTO (1-Klik)**: menjalankan `Scan -> Fetch -> Antigravity Runner (otomatis jika `agy` atau `ANTIGRAVITY_LS_ADDRESS` aktif, atau jeda manual) -> Review -> Push Dry-Run -> Konfirmasi -> Push Apply`.
2. **Scan**: memindai semua spreadsheet & Moodle untuk melihat antrean tugas kosong.
3. **Fetch**: mengunduh PDF submission, soal (`intro.md` + lampiran), dan membuat folder batch + `GRADING_PROMPT.md` + `.agent/rules/iflab-grading.md`.
4. **Review**: memvalidasi `grades-draft.json` dan menampilkan tabel nilai, keterlambatan, plagiat, dan mismatch NPM.
5. **Push (Dry-Run)**: simulasi pengiriman nilai tanpa mengubah data.
6. **Push (Apply)**: mengirim nilai nyata ke Moodle & spreadsheet setelah konfirmasi.
7. **Buka folder workspace Antigravity**: membuka folder workspace di Windows Explorer.
8. **Keluar**.

### Mode Subcommand Langsung

```powershell
# Pindai semua course atau filter 1 course / pertemuan
IflabGrader.Cli.exe scan
IflabGrader.Cli.exe scan --course 830 --meeting 1

# Unduh PDF dan siapkan workspace Antigravity
IflabGrader.Cli.exe fetch --course 830 --meeting 1

# Review dan validasi hasil penilaian
IflabGrader.Cli.exe review
IflabGrader.Cli.exe review --batch 830_3IA20_P1_K --allow-npm-mismatch

# Simulasi push (default aman, tidak mengubah data)
IflabGrader.Cli.exe push --batch 830_3IA20_P1_K --allow-npm-mismatch

# Push nyata ke Moodle dan spreadsheet
IflabGrader.Cli.exe push --batch 830_3IA20_P1_K --apply --allow-npm-mismatch

# Pipeline 1-klik langsung dari CLI
IflabGrader.Cli.exe auto --course 830
```

---

## Logging & Keamanan

- **`logs/app-YYYY-MM-DD.log`**: log proses terstruktur dan ringkas di direktori yang sama dengan `IflabGrader.Cli.exe`.
- **`logs/api-YYYY-MM-DD.log`**: log request dan response HTTP mentah (as-is) untuk audit panggilan API Moodle, Google, dan Antigravity (file biner seperti PDF/XLSX dicatat sebagai metadata ukuran byte agar log tetap terbaca).
- **`push-log.jsonl`**: log audit di folder workspace Antigravity untuk mencegah double-submit.
- `.gitignore` mengecualikan `appsettings.json`, `secrets/`, `logs/`, dan `push-log.jsonl` agar kredensial dan data mentah tidak pernah masuk ke Git.
