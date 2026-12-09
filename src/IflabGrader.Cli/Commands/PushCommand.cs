using System.CommandLine;
using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace IflabGrader.Cli.Commands;

public static class PushCommand
{
    public static Command Build(IServiceProvider services)
    {
        var batchOpt = new Option<string?>("--batch") { Description = "Nama batch tertentu (kosongkan untuk semua batch)." };
        var applyOpt = new Option<bool>("--apply") { Description = "Eksekusi push nyata ke Moodle dan spreadsheet (default: dry-run)." };
        var moodleOnlyOpt = new Option<bool>("--moodle-only") { Description = "Hanya kirim nilai ke Moodle." };
        var sheetsOnlyOpt = new Option<bool>("--sheets-only") { Description = "Hanya update nilai ke spreadsheet." };
        var allowMismatchOpt = new Option<bool>("--allow-npm-mismatch") { Description = "Izinkan push untuk baris dengan warning mismatch NPM." };
        var forceOpt = new Option<bool>("--force") { Description = "Abaikan push-log.jsonl dan kirim ulang." };

        var cmd = new Command("push", "Kirim nilai dari grades-draft.json ke Moodle dan spreadsheet (default: --dry-run).");
        cmd.Options.Add(batchOpt);
        cmd.Options.Add(applyOpt);
        cmd.Options.Add(moodleOnlyOpt);
        cmd.Options.Add(sheetsOnlyOpt);
        cmd.Options.Add(allowMismatchOpt);
        cmd.Options.Add(forceOpt);

        cmd.SetAction(async (parseResult, ct) =>
        {
            var opts = new PushOptions(
                BatchId: parseResult.GetValue(batchOpt),
                Apply: parseResult.GetValue(applyOpt),
                MoodleOnly: parseResult.GetValue(moodleOnlyOpt),
                SheetsOnly: parseResult.GetValue(sheetsOnlyOpt),
                AllowNpmMismatch: parseResult.GetValue(allowMismatchOpt),
                Force: parseResult.GetValue(forceOpt));
            return await ExecuteAsync(services, opts, ct);
        });

        return cmd;
    }

    public static async Task<int> ExecuteAsync(
        IServiceProvider services,
        PushOptions opts,
        CancellationToken ct,
        bool showHeader = true,
        bool showLogo = true)
    {
        var settings = services.GetRequiredService<AppSettings>();
        var pushSvc = services.GetRequiredService<PushService>();

        var modeLabel = opts.Apply ? "APPLY (EKSEKUSI NYATA)" : "DRY-RUN (SIMULASI)";
        if (showHeader)
        {
            ConsoleUi.RenderHeader("push", settings.Assistant.Name, $"Mode: {modeLabel}", showLogo: showLogo);
        }

        PushReport report = null!;
        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Line)
            .StartAsync(opts.Apply ? "Mengirim nilai ke Moodle dan spreadsheet..." : "Memvalidasi dan menyusun rencana push (dry-run)...", async _ =>
            {
                report = await pushSvc.PushAsync(opts, ct);
            });

        if (report.BlockingIssues.Count > 0)
        {
            ConsoleUi.RenderErrorState(
                "Push Dibatalkan",
                $"Terdapat {report.BlockingIssues.Count} masalah validasi yang memblokir push.",
                $"Jalankan {ConsoleUi.ExeName} review untuk melihat detail dan perbaiki grades-draft.json.");
            ConsoleUi.RenderWarnings(report.BlockingIssues.Select(i => $"[{i.StudentNpm}] {i.StudentName}: {i.Message}").ToList());
            return 1;
        }

        if (report.Items.Count == 0)
        {
            ConsoleUi.RenderEmptyState(
                "Tidak ada item nilai yang perlu di-push.",
                $"Jalankan {ConsoleUi.ExeName} review untuk memeriksa isi batch.");
            return 0;
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey)
            .AddColumn("Batch")
            .AddColumn("NPM")
            .AddColumn("Nama")
            .AddColumn("Nilai")
            .AddColumn("Sel")
            .AddColumn("Moodle")
            .AddColumn("Sheet")
            .AddColumn("Status");

        foreach (var item in report.Items)
        {
            table.AddRow(
                Markup.Escape(item.BatchId),
                Markup.Escape(item.Npm),
                Markup.Escape(item.StudentName),
                $"[bold]{item.Score}[/]",
                Markup.Escape(item.TargetCellA1),
                item.MoodleUpdated ? "[green]Ya[/]" : "[grey]Tidak[/]",
                item.SheetUpdated ? "[green]Ya[/]" : "[grey]Tidak[/]",
                item.Status.StartsWith("Pushed", StringComparison.Ordinal) ? $"[green]{Markup.Escape(item.Status)}[/]" : $"[yellow]{Markup.Escape(item.Status)}[/]");
        }

        AnsiConsole.Write(table);
        AnsiConsole.WriteLine();

        if (showHeader)
        {
            if (report.IsDryRun)
            {
                AnsiConsole.MarkupLine("[yellow]Mode DRY-RUN selesai: tidak ada data yang diubah.[/]");
                AnsiConsole.MarkupLine($"Jika rencana di atas sudah benar, jalankan: [bold]{Markup.Escape(ConsoleUi.ExeName)} push --apply[/]");
            }
            else
            {
                AnsiConsole.MarkupLine("[green]Push selesai dan tercatat di push-log.jsonl.[/]");
            }
        }

        return 0;
    }
}
