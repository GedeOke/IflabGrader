using System.CommandLine;
using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace IflabGrader.Cli.Commands;

public static class AutoCommand
{
    public static Command Build(IServiceProvider services)
    {
        var courseOpt = new Option<int?>("--course") { Description = "Filter berdasarkan course ID Moodle." };
        var meetingOpt = new Option<int?>("--meeting") { Description = "Filter berdasarkan nomor pertemuan." };
        var allowMismatchOpt = new Option<bool>("--allow-npm-mismatch") { Description = "Izinkan baris dengan warning mismatch NPM." };

        var cmd = new Command("auto", "Pipeline 1-klik: Scan -> Fetch -> Tunggu Antigravity -> Review -> Push.");
        cmd.Options.Add(courseOpt);
        cmd.Options.Add(meetingOpt);
        cmd.Options.Add(allowMismatchOpt);

        cmd.SetAction(async (parseResult, ct) =>
            await ExecuteAsync(
                services,
                parseResult.GetValue(courseOpt),
                parseResult.GetValue(meetingOpt),
                parseResult.GetValue(allowMismatchOpt),
                ct));

        return cmd;
    }

    public static async Task<int> ExecuteAsync(
        IServiceProvider services,
        int? courseId,
        int? meeting,
        bool allowMismatch,
        CancellationToken ct,
        ScanScopeOverride? scopeOverride = null,
        string headerCommandName = "auto",
        bool showLogo = true)
    {
        var settings = services.GetRequiredService<AppSettings>();
        var fetchSvc = services.GetRequiredService<FetchService>();
        var reviewSvc = services.GetRequiredService<ReviewService>();

        var assistantLabel = scopeOverride is not null
            ? $"{scopeOverride.AssistantName} (Backup oleh {settings.Assistant.Name})"
            : settings.Assistant.Name;
        var subtitle = scopeOverride is not null
            ? $"Backup Asisten | Project: {settings.Antigravity.ProjectName}"
            : $"Pipeline 1-Klik | Project: {settings.Antigravity.ProjectName}";

        ConsoleUi.RenderHeader(headerCommandName, assistantLabel, subtitle, showLogo: showLogo);

        // 1. Scan + Fetch
        FetchReport fetchReport = null!;
        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Line)
            .StartAsync("Tahap 1/4: Scan Moodle & Spreadsheet lalu unduh PDF submission...", async _ =>
            {
                fetchReport = await fetchSvc.FetchAsync(courseId, meeting, ct, scopeOverride);
            });

        ConsoleUi.RenderWarnings(fetchReport.Warnings);

        if (fetchReport.Batches.Count == 0)
        {
            ConsoleUi.RenderEmptyState(
                "Semua tugas pada range asisten sudah dinilai atau belum melewati deadline.",
                "Tidak ada tindakan lanjutan yang dibutuhkan.");
            return 0;
        }

        AnsiConsole.MarkupLine($"[green]Tahap 1 selesai:[/] {fetchReport.Batches.Count} batch disiapkan di [bold]{Markup.Escape(fetchReport.AntigravityProjectPath)}[/]");
        AnsiConsole.WriteLine();

        // 2. Auto-trigger Antigravity runner only for batches that still have pending NeedsAiGrading PDFs
        var agyRunner = services.GetRequiredService<IAntigravityRunner>();
        var batchIds = fetchReport.Batches.Select(b => b.BatchId).ToList();
        var pendingBatchIds = await GetPendingAiBatchIdsAsync(reviewSvc, batchIds, allowMismatch, ct);
        var pendingBeforeAuto = await CountPendingAiAsync(reviewSvc, pendingBatchIds, allowMismatch, ct);
        if (pendingBeforeAuto > 0)
        {
            AntigravityRunResult runResult = null!;
            var statusLock = new object();
            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Line)
                .StartAsync($"Tahap 2/4: Menilai otomatis {pendingBatchIds.Count} batch ({pendingBeforeAuto} PDF) via Antigravity...", async ctx =>
                {
                    runResult = await agyRunner.RunGradingAsync(
                        fetchReport.AntigravityProjectPath,
                        pendingBatchIds,
                        ct,
                        progress =>
                        {
                            lock (statusLock)
                            {
                                var failPart = progress.FailedCount > 0 ? $" | Gagal: {progress.FailedCount}" : string.Empty;
                                ctx.Status(
                                    $"Tahap 2/4: Selesai {progress.CompletedCount}/{progress.TotalCount} batch | Aktif: {progress.ActiveCount}{failPart} | {Markup.Escape(progress.BatchId)} ({Markup.Escape(progress.Status)})");
                            }
                        });
                });

            if (runResult.ExecutedAutomatically)
            {
                AnsiConsole.MarkupLine($"[green]Tahap 2 selesai ({Markup.Escape(runResult.ModeUsed)}):[/] {Markup.Escape(runResult.Message)}");
            }
            else
            {
                AnsiConsole.MarkupLine($"[yellow]Mode otomatis tidak tersedia ({Markup.Escape(runResult.ModeUsed)}):[/] {Markup.Escape(runResult.Message)}");
            }
        }

        while (!ct.IsCancellationRequested)
        {
            var pendingAiCount = await CountPendingAiAsync(reviewSvc, batchIds, allowMismatch, ct);

            if (pendingAiCount == 0)
            {
                break;
            }

            var panel = new Panel(
                $"Masih ada [bold]{pendingAiCount}[/] submission PDF yang menunggu penilaian AI di Antigravity.\n" +
                $"1. Buka folder project: [bold]{Markup.Escape(fetchReport.AntigravityProjectPath)}[/]\n" +
                $"2. Jalankan penilaian di Antigravity sesuai [bold]GRADING_PROMPT.md[/].\n" +
                "3. Setelah selesai, tekan [bold]Enter[/] di sini untuk lanjut Review & Push (atau ketik [yellow]q[/] lalu Enter untuk berhenti).")
            {
                Header = new PanelHeader(" Tahap 2/4: Menunggu Penilaian Antigravity "),
                Border = BoxBorder.Rounded,
                BorderStyle = new Style(Color.Grey)
            };
            AnsiConsole.Write(panel);

            var input = (Console.ReadLine() ?? string.Empty).Trim();
            if (input.Equals("q", StringComparison.OrdinalIgnoreCase))
            {
                AnsiConsole.MarkupLine("[yellow]Pipeline dijeda. Jalankan menu Review / Push kapan saja setelah Antigravity selesai.[/]");
                return 0;
            }
        }

        // 3. Review & Validation
        ConsoleUi.RenderSectionRule("Tahap 3/4: Review & Validasi Draft Nilai");
        AnsiConsole.WriteLine();
        var reviewExit = 0;
        foreach (var bid in batchIds)
        {
            var code = await ReviewCommand.ExecuteAsync(services, bid, allowMismatch, ct, showHeader: false);
            if (code != 0) reviewExit = code;
        }

        if (reviewExit != 0)
        {
            ConsoleUi.RenderErrorState(
                "Pipeline Dihentikan di Tahap Validasi",
                "Ada temuan validasi yang memblokir push (mis. NPM mismatch belum dikonfirmasi atau skor di luar batas).",
                "Perbaiki grades-draft.json atau jalankan ulang dengan opsi izinkan NPM mismatch.");
            return 1;
        }

        // 3b. Render executive summary (non-submitters, late, plagiarism, scores & full reasons)
        await SummaryCommand.RenderSummaryAsync(services, batchId: null, batchIdsFilter: batchIds, ct);

        // 3c. Optional quick manual score override before push
        if (await QuickOverrideHelper.RunInteractiveOverrideAsync(services, batchIds, ct))
        {
            await SummaryCommand.RenderSummaryAsync(services, batchId: null, batchIdsFilter: batchIds, ct);

            var recheckExit = 0;
            foreach (var bid in batchIds)
            {
                var code = await ReviewCommand.ExecuteAsync(services, bid, allowMismatch, ct, showHeader: false);
                if (code != 0) recheckExit = code;
            }

            if (recheckExit != 0)
            {
                ConsoleUi.RenderErrorState(
                    "Pipeline Dihentikan Setelah Koreksi Manual",
                    "Hasil koreksi manual masih memiliki temuan validasi.",
                    "Perbaiki grades-draft.json lalu jalankan review & push.");
                return 1;
            }
        }

        // 4. Push Dry-Run -> Confirm -> Apply
        ConsoleUi.RenderSectionRule("Tahap 4/4: Simulasi Push (Dry-Run)");
        AnsiConsole.WriteLine();
        var dryExit = 0;
        foreach (var bid in batchIds)
        {
            var code = await PushCommand.ExecuteAsync(services, new PushOptions(BatchId: bid, Apply: false, AllowNpmMismatch: allowMismatch), ct, showHeader: false);
            if (code != 0) dryExit = code;
        }

        if (dryExit != 0)
        {
            ConsoleUi.RenderErrorState(
                "Simulasi Push Gagal",
                "Ada batch yang gagal validasi pada tahap dry-run.",
                "Periksa output di atas sebelum melakukan push nyata.");
            return 1;
        }

        var proceed = AnsiConsole.Confirm("[yellow]Kirim semua nilai di atas secara nyata ke Moodle dan Spreadsheet sekarang?[/]", defaultValue: false);
        if (!proceed)
        {
            AnsiConsole.MarkupLine("[grey]Push nyata dibatalkan. Tidak ada data yang diubah.[/]");
            return 0;
        }

        var applyExit = 0;
        foreach (var bid in batchIds)
        {
            var code = await PushCommand.ExecuteAsync(services, new PushOptions(BatchId: bid, Apply: true, AllowNpmMismatch: allowMismatch), ct, showHeader: false);
            if (code != 0) applyExit = code;
        }

        if (applyExit != 0)
        {
            ConsoleUi.RenderErrorState(
                "Push Selesai dengan Kegagalan Sebagian",
                "Satu atau lebih batch gagal saat push nyata.",
                "Periksa log di logs/app-YYYY-MM-DD.log dan jalankan push ulang (idempotent).");
            return 1;
        }

        AnsiConsole.MarkupLine("[green bold]Auto pipeline selesai: semua nilai berhasil dikirim ke Moodle dan Spreadsheet.[/]");
        return 0;
    }

    private static async Task<List<string>> GetPendingAiBatchIdsAsync(
        ReviewService reviewSvc,
        IReadOnlyList<string> batchIds,
        bool allowMismatch,
        CancellationToken ct)
    {
        var result = new List<string>();
        foreach (var bid in batchIds)
        {
            var reviewed = await reviewSvc.ReviewAsync(bid, allowMismatch, ct);
            var hasPending = reviewed.SelectMany(r => r.Draft.Entries)
                .Any(e => e.WorkStatus == StudentWorkStatus.NeedsAiGrading && !e.FinalScore.HasValue);
            if (hasPending) result.Add(bid);
        }

        return result;
    }

    private static async Task<int> CountPendingAiAsync(
        ReviewService reviewSvc,
        IReadOnlyList<string> batchIds,
        bool allowMismatch,
        CancellationToken ct)
    {
        var count = 0;
        foreach (var bid in batchIds)
        {
            var reviewed = await reviewSvc.ReviewAsync(bid, allowMismatch, ct);
            count += reviewed.SelectMany(r => r.Draft.Entries)
                .Count(e => e.WorkStatus == StudentWorkStatus.NeedsAiGrading && !e.FinalScore.HasValue);
        }

        return count;
    }
}
