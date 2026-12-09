<p align="center">
  <img src="src/IflabGrader.Cli/Assets/logo.png" alt="IFLab Grader Logo" width="84" />
</p>

# Panduan Setup Pengguna Baru (`IflabGrader CLI`)

Panduan ini disusun untuk asisten praktikum IFLab Gunadarma yang baru pertama kali memasang `IflabGrader.Cli.exe` di Windows. Seluruh langkah cukup dilakukan sekali; setelah itu pemakaian harian tinggal memilih menu **Auto (1-Klik)** atau **Backup Asisten**.

---

## Yang Perlu Disiapkan

| Kebutuhan | Keterangan |
| :--- | :--- |
| **Windows x64** | Tidak perlu install .NET Runtime atau .NET SDK; file rilis sudah self-contained. |
| **Akun Moodle IFLab** | Username dan password portal `praktikum-iflab.gunadarma.ac.id` dengan hak akses penilai (`grader`). |
| **Akun Google** | Email Google yang memiliki izin **Editor** pada spreadsheet nilai praktikum. |
| **Antigravity CLI (`agy.exe`)** | Untuk penilaian PDF otomatis secara paralel. Jika belum terpasang, aplikasi tetap bisa dipakai dalam mode manual. |

---

## Langkah 1: Unduh dan Ekstrak Aplikasi

1. Buka halaman [GitHub Releases](https://github.com/GedeOke/IflabGrader/releases/latest).
2. Unduh file `IflabGrader-v1.6.2-win-x64.zip`.
3. Ekstrak ke satu folder khusus, misalnya `D:\IFLAB\IflabGrader\`.
4. Buat satu subfolder kosong bernama `secrets` di dalamnya.

Struktur folder akhir setelah semua langkah selesai:

```text
D:\IFLAB\IflabGrader\
├── IflabGrader.Cli.exe
├── agy.exe                          # opsional: taruh di sini atau gunakan agy dari PATH
├── appsettings.json                 # disalin dari appsettings.example.json
├── appsettings.example.json
├── nlog.config
├── README.md
├── secrets\
│   ├── google-oauth-client.json     # hasil unduhan dari Google Cloud Console
│   ├── google-token-store\          # dibuat otomatis saat login Google pertama kali
│   └── moodle-session.json          # dibuat otomatis saat login Moodle pertama kali
└── logs\                            # dibuat otomatis saat aplikasi dijalankan
```

---

## Langkah 2: Pasang Antigravity CLI (`agy.exe`)

Buka PowerShell biasa, lalu jalankan perintah berikut untuk memasang dan login ke Antigravity CLI:

```powershell
irm https://antigravity.google/cli/install.ps1 | iex
agy login
```

Verifikasi bahwa daftar model aktif terbaca:

```powershell
agy models
```

Jika perintah di atas menampilkan daftar model, Antigravity CLI sudah siap dipakai. Kamu boleh membiarkan `"CliCommand": "agy"` di `appsettings.json`, atau menyalin `agy.exe` ke folder `D:\IFLAB\IflabGrader\` lalu mengisinya dengan path lengkap `D:\IFLAB\IflabGrader\agy.exe`.

---

## Langkah 3: Buat Google OAuth Desktop JSON (Sekali Saja)

Langkah ini gratis dan hanya perlu dilakukan satu kali per akun Google:

1. Buka [Google Cloud Console](https://console.cloud.google.com/) dan buat project baru (misalnya `IFLabGrader`).
2. Masuk ke **APIs & Services > Library**, lalu aktifkan dua API berikut:
   - **Google Sheets API**
   - **Google Drive API**
3. Masuk ke **Google Auth Platform > Audience** (atau **OAuth consent screen**):
   - Pilih tipe **External**, isi nama aplikasi `IFLabGrader` dan email kamu.
   - Di bagian **Test users**, klik **+ Add users**, masukkan email Google kamu yang punya akses edit ke spreadsheet praktikum, lalu klik **Save**.
4. Masuk ke **APIs & Services > Credentials > + Create Credentials > OAuth client ID**:
   - Pilih **Application type: Desktop app**.
   - Klik **Create**, lalu klik **Download JSON**.
5. Simpan file JSON tersebut ke `D:\IFLAB\IflabGrader\secrets\google-oauth-client.json`.

---

## Langkah 4: Konfigurasi `appsettings.json`

1. Salin `appsettings.example.json` menjadi `appsettings.json` di folder yang sama dengan `IflabGrader.Cli.exe`.
2. Buka `appsettings.json` dengan Notepad atau VS Code, lalu sesuaikan field berikut:

| Bagian | Field | Isi yang Diharapkan |
| :--- | :--- | :--- |
| `Moodle` | `Username`, `Password` | Akun Moodle IFLab kamu (password juga bisa diisi lewat environment variable `IFLAB__Moodle__Password`). |
| `Moodle` | `SessionCachePath` | Path simpan sesi Moodle, misalnya `D:\\IFLAB\\IflabGrader\\secrets\\moodle-session.json`. |
| `Assistant` | `Name` | Nama kamu **persis** seperti yang tertulis di kolom `ASISTEN` pada spreadsheet (pencocokan eksak agar nama mirip tidak tertukar). |
| `Google` | `ClientSecretsPath` | Path lengkap ke file OAuth JSON di folder `secrets\`. |
| `Google` | `TokenStorePath` | Path folder penyimpanan token Google, misalnya `D:\\IFLAB\\IflabGrader\\secrets\\google-token-store`. |
| `Antigravity` | `WorkspaceRoot` | Folder tempat menyimpan PDF submission, soal, dan draft nilai (misalnya `D:\\IFLAB\\GradingWorkspace`). |
| `Antigravity` | `CliCommand` | `"agy"` atau path lengkap ke `agy.exe`. |
| `Antigravity` | `Model` | Biarkan `"auto"` agar otomatis mendeteksi model aktif (`low` untuk Activity, `medium` untuk Laporan Akhir). |
| `Antigravity` | `MaxConcurrency` | Jumlah batch paralel (default `3`). |
| `Spreadsheets` | `Url`, `Kelas`, `CourseName` | Daftar link spreadsheet kelas kamu. Mengisi `Kelas` (misal `"3IA20"`) dan `CourseName` (misal `"SBD 1 \| 3IA20"`) sesuai judul di IFLab memastikan pencocokan course selalu tepat. |

Contoh konfigurasi minimal untuk 1 kelas:

```json
"Spreadsheets": [
  {
    "Url": "https://docs.google.com/spreadsheets/d/ID_SPREADSHEET_KAMU/edit?gid=0#gid=0",
    "Kelas": "3IA20",
    "CourseName": "SBD 1 | 3IA20",
    "TabName": null,
    "CourseIdOverride": null,
    "TotalMeetingsOverride": null
  }
]
```

> Catatan: pada JSON Windows, gunakan garis miring ganda (`\\`) untuk pemisah folder (contoh: `D:\\IFLAB\\IflabGrader\\secrets\\google-oauth-client.json`).

---

## Langkah 5: Jalankan dan Verifikasi Pertama Kali

Jalankan aplikasi dari folder instalasi:

```powershell
D:\IFLAB\IflabGrader\IflabGrader.Cli.exe
```

1. Pilih **Langkah Manual > Scan antrean penilaian & deadline** untuk memastikan koneksi ke Moodle dan semua spreadsheet berjalan normal.
2. Pada pemakaian pertama, browser akan terbuka satu kali untuk meminta izin Google Sheets dan Google Drive. Jika muncul layar *Google hasn't verified this app*, klik **Continue** lalu **Allow**.
3. Setelah tabel `scan` tampil dengan benar, sesi Moodle dan token Google otomatis tersimpan di folder `secrets\`.
4. Untuk operasional mingguan:
   - Pilih **Pipeline Utama > Auto (1-Klik)** untuk menilai semua kelas milikmu sendiri.
   - Pilih **Pipeline Utama > Backup Asisten** jika AT meminta kamu membantu menilai kelas asisten lain (tanpa perlu mengubah `appsettings.json`).
   - Pilih **Workspace > Clean / arsipkan batch** setelah selesai push agar folder `batches\` tetap rapi tiap minggu.

---

## Troubleshooting Cepat

| Gejala | Penyebab Umum | Solusi |
| :--- | :--- | :--- |
| **`Error 403: access_denied`** saat login Google | Email Google belum dimasukkan ke daftar Test Users di OAuth consent screen. | Buka Google Cloud Console > **Google Auth Platform > Audience > Test users**, tambahkan email kamu, lalu coba lagi. |
| **`0 students under assistant '...'`** saat `scan` | Ejaan `Assistant.Name` di `appsettings.json` berbeda dengan kolom `ASISTEN` di spreadsheet. | Samakan persis huruf dan spasi `Assistant.Name` dengan teks di kolom `ASISTEN` spreadsheet. |
| **`Could not auto-match spreadsheet`** | Judul file Drive tidak memuat kode kelas atau nama course. | Isi `Kelas` dan `CourseName` (atau `CourseIdOverride`) pada entri spreadsheet terkait di `appsettings.json`. |
| **Mode otomatis tidak aktif (masuk mode manual)** | `agy.exe` belum terpasang atau path `CliCommand` salah. | Jalankan `agy --version` di PowerShell; pastikan path `CliCommand` di `appsettings.json` sesuai. |
| **Push diblokir karena `NPM Mismatch`** | Nomor NPM di spreadsheet bergeser atau berbeda dengan akun Moodle mahasiswa tersebut. | Periksa nama mahasiswa pada tabel `review`/`summary`. Jika sudah benar orangnya, jalankan ulang dengan opsi izinkan NPM mismatch (`y` atau `--allow-npm-mismatch`). |
