using System.CommandLine;
using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace IflabGrader.Cli.Commands;

public static class ScanCommand
{
    public static Command Build(IServiceProvider services)
    {
        var courseOpt = new Option<int?>("--course") { Description = "Filter berdasarkan course ID Moodle." };
        var meetingOpt = new Option<int?>("--meeting") { Description = "Filter berdasarkan nomor pertemuan (1..N)." };

        var cmd = new Command("scan", "Pindai spreadsheet dan Moodle untuk melihat tugas yang perlu dinilai.");
        cmd.Options.Add(courseOpt);
        cmd.Options.Add(meetingOpt);

        cmd.SetAction(async (parseResult, ct) =>
            await ExecuteAsync(services, parseResult.GetValue(courseOpt), parseResult.GetValue(meetingOpt), ct));

        return cmd;
    }

    public static async Task<int> ExecuteAsync(IServiceProvider services, int? courseId, int? meeting, CancellationToken ct)
    {
        var settings = services.GetRequiredService<AppSettings>();
        var scanSvc = services.GetRequiredService<ScanService>();

        ConsoleUi.RenderHeader("scan", settings.Assistant.Name, $"{settings.Spreadsheets.Count} spreadsheet dikonfigurasi");

        ScanReport report = null!;
        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Line)
            .StartAsync("Membaca spreadsheet dan memeriksa status submission di Moodle...", async _ =>
            {
                report = await scanSvc.ScanAsync(courseId, meeting, ct);
            });

        if (report.Batches.Count == 0)
        {
            ConsoleUi.RenderEmptyState(
                "Tidak ada batch tugas yang ditemukan sesuai filter atau konfigurasi spreadsheet.",
                "Periksa daftar Spreadsheets dan Assistant.Name di appsettings.json.");
            ConsoleUi.RenderWarnings(report.Warnings);
            return 0;
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("Batch ID")
            .AddColumn("Kelas")
            .AddColumn("Target Sel")
            .AddColumn("Perlu AI")
            .AddColumn("Auto-0")
            .AddColumn("Sync Sheet")
            .AddColumn("Tunggu DL")
            .AddColumn("Sudah")
            .AddColumn("Deadline")
            .AddColumn("Warning");

        var totalActionable = 0;
        var totalAwaitingDeadline = 0;
        var now = DateTimeOffset.Now;
        foreach (var b in report.Batches)
        {
            var aiCount = b.Students.Count(s => s.Status == StudentWorkStatus.NeedsAiGrading);
            var zeroCount = b.Students.Count(s => s.Status == StudentWorkStatus.NeedsAutoZero);
            var syncCount = b.Students.Count(s => s.Status == StudentWorkStatus.SyncToSheetOnly);
            var awaitingCount = b.Students.Count(s => s.Status == StudentWorkStatus.AwaitingDeadline);
            var doneCount = b.Students.Count(s => s.Status == StudentWorkStatus.AlreadyGraded);
            var warnCount = b.Students.Count(s =>
                s.Status is StudentWorkStatus.ConflictSheetOnly or StudentWorkStatus.UnmatchedStudent
                || s.Match.Status is MatchStatus.NpmMismatchWarning or MatchStatus.NameMismatchWarning);

            totalActionable += aiCount + zeroCount + syncCount;
            totalAwaitingDeadline += awaitingCount;

            var deadlineMarkup = b.Assignment.DueDate.HasValue
                ? (b.Assignment.DueDate.Value > now
                    ? $"[cyan]{b.Assignment.DueDate.Value.ToLocalTime():dd MMM yyyy HH:mm}[/]"
                    : $"[grey]{b.Assignment.DueDate.Value.ToLocalTime():dd MMM yyyy HH:mm}[/]")
                : "[grey]-[/]";

            table.AddRow(
                Markup.Escape(b.BatchId),
                Markup.Escape(b.Sheet.Kelas),
                $"P{b.TargetSheetMeeting}/{b.TargetSubColumn} ({b.TargetColumnA1})",
                aiCount > 0 ? $"[cyan bold]{aiCount}[/]" : "[grey]0[/]",
                zeroCount > 0 ? $"[yellow]{zeroCount}[/]" : "[grey]0[/]",
                syncCount > 0 ? $"[yellow]{syncCount}[/]" : "[grey]0[/]",
                awaitingCount > 0 ? $"[cyan]{awaitingCount}[/]" : "[grey]0[/]",
                $"[green]{doneCount}[/]",
                deadlineMarkup,
                warnCount > 0 ? $"[red]{warnCount}[/]" : "[grey]0[/]");
        }

        AnsiConsole.Write(table);
        ConsoleUi.RenderWarnings(report.Warnings);

        AnsiConsole.WriteLine();
        if (totalActionable > 0)
        {
            AnsiConsole.MarkupLine($"Total antrean aktif: [cyan bold]{totalActionable}[/] item. Langkah berikutnya: [cyan]iflab-grader fetch[/]");
        }
        else
        {
            AnsiConsole.MarkupLine("[green]Semua tugas pada range asisten ini sudah dinilai atau menunggu deadline.[/]");
        }

        if (totalAwaitingDeadline > 0)
        {
            var upcoming = report.Batches
                .Where(b => b.Students.Any(s => s.Status == StudentWorkStatus.AwaitingDeadline))
                .OrderBy(b => b.Assignment.DueDate ?? DateTimeOffset.MaxValue)
                .ToList();
            AnsiConsole.MarkupLine($"[cyan]Menunggu deadline:[/] {totalAwaitingDeadline} mahasiswa pada {upcoming.Count} tugas.");
        }

        return 0;
    }
}
