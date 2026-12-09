using IflabGrader.Core.Config;

namespace IflabGrader.Infrastructure.Workspace;

public static class AntigravityPromptWriter
{
    public static string BuildWorkspaceRuleMarkdown(AntigravitySettings agy, GradingSettings grading)
    {
        return $"""
            # {agy.ProjectName} Grading Rules

            Project ini adalah workspace penilaian praktikum IFLab Gunadarma yang digenerate otomatis oleh `iflab-grader`.

            ## Instruksi Penilaian (dari appsettings.json)
            {agy.PromptInstructions}

            ## Aturan Wajib
            1. Skala nilai objektif adalah `{grading.MinScore}` sampai `{grading.MaxScore}` untuk Moodle maupun spreadsheet.
            2. Mahasiswa yang tidak mengumpulkan (`auto_zero: true`) wajib tetap bernilai `{grading.NonSubmissionScore}`.
            3. Khusus batch `LaporanAkhir`, bandingkan logika, kode, query, dan struktur antar seluruh PDF dalam folder `submissions/` (termasuk folder `submissions/reference/` jika tersedia sebagai pembanding lintas hari). Jika terindikasi plagiat atau logika identik, set `plagiarism_flag: true`, isi `plagiarism_peers` dengan NPM terkait, dan set `final_score: {grading.PlagiarismScore}` (jangan mengubah nilai entry `AlreadyGraded`).
            4. Jika `is_late: true` dan bukan plagiat, hitung `final_score = max({grading.MinScoreAfterPenalty}, raw_score - {grading.LatePenaltyPoints})`.
            5. Jangan pernah mengubah field identitas (`userId`, `sheetNpm`, `moodleNpm`, `studentName`, `sheetRow`, `targetCellA1`, `targetColumnIndex`, `matchStatus`).
            6. Baca seluruh instruksi soal di `soal/intro.md` beserta semua file gambar/capture dan lampiran PJ yang ada di folder `soal/`.
            7. Tulis hasil penilaian langsung ke `grades-draft.json` dengan JSON valid dan feedback singkat yang jelas dalam bahasa Indonesia.
            """;
    }

    public static string BuildPromptMarkdown(AntigravitySettings agy, GradingSettings grading)
    {
        return $"""
            # Prompt Penilaian Batch ({agy.ProjectName})

            Gunakan perintah singkat berikut saat membuka project `{agy.ProjectName}` di Antigravity:

            > Nilai semua batch di folder `batches/` yang `grades-draft.json`-nya masih memiliki entry `workStatus: "NeedsAiGrading"` dengan `finalScore: null`. Baca `batch-manifest.json`, folder `soal/`, dan seluruh PDF di `submissions/` per batch secara menyeluruh, lalu tulis hasil ke `grades-draft.json`.

            ## Ringkasan Parameter Aktif
            - Skala nilai: `{grading.MinScore}` sampai `{grading.MaxScore}`
            - Nilai tidak mengumpulkan: `{grading.NonSubmissionScore}`
            - Nilai plagiat Laporan Akhir (LA): `{grading.PlagiarismScore}`
            - Pengurang poin keterlambatan: `{grading.LatePenaltyPoints}` (batas bawah `{grading.MinScoreAfterPenalty}`)

            ## Instruksi Kustom
            {agy.PromptInstructions}
            """;
    }
}
