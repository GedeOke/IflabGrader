using System.CommandLine;
using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace IflabGrader.Cli.Commands;

public static class FetchCommand
{
    public static Command Build(IServiceProvider services)
    {
        var courseOpt = new Option<int?>("--course") { Description = "Filter berdasarkan course ID Moodle." };
        var meetingOpt = new Option<int?>("--meeting") { Description = "Filter berdasarkan nomor pertemuan." };

        var cmd = new Command("fetch", "Unduh PDF submission, soal, dan siapkan folder project Antigravity.");
        cmd.Options.Add(courseOpt);
        cmd.Options.Add(meetingOpt);

        cmd.SetAction(async (parseResult, ct) =>
            await ExecuteAsync(services, parseResult.GetValue(courseOpt), parseResult.GetValue(meetingOpt), ct));

        return cmd;
    }

    public static async Task<int> ExecuteAsync(IServiceProvider services, int? courseId, int? meeting, CancellationToken ct, bool showLogo = true)
    {
        var settings = services.GetRequiredService<AppSettings>();
        var fetchSvc = services.GetRequiredService<FetchService>();

        ConsoleUi.RenderHeader("fetch", settings.Assistant.Name, $"Project: {settings.Antigravity.ProjectName}", showLogo: showLogo);

        FetchReport report = null!;
        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Line)
            .StartAsync("Mengunduh soal, PDF mahasiswa, dan membuat manifest batch...", async _ =>
            {
                report = await fetchSvc.FetchAsync(courseId, meeting, ct);
            });

        if (report.Batches.Count == 0)
        {
            ConsoleUi.RenderEmptyState(
                "Tidak ada batch baru yang perlu diunduh saat ini.",
                $"Jalankan {ConsoleUi.ExeName} scan untuk melihat status lengkap tiap pertemuan.");
            ConsoleUi.RenderWarnings(report.Warnings);
            return 0;
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey)
            .AddColumn("Batch ID")
            .AddColumn("PDF Diunduh")
            .AddColumn("Auto-Zero")
            .AddColumn("Sync Sheet")
            .AddColumn("Mismatch NPM")
            .AddColumn("Folder");

        foreach (var b in report.Batches)
        {
            table.AddRow(
                $"[bold]{Markup.Escape(b.BatchId)}[/]",
                b.PdfCount.ToString(),
                b.AutoZeroCount.ToString(),
                b.SyncOnlyCount.ToString(),
                b.MismatchCount > 0 ? $"[yellow]{b.MismatchCount}[/]" : "[grey]0[/]",
                Markup.Escape(b.BatchDirectory));
        }

        AnsiConsole.Write(table);
        ConsoleUi.RenderWarnings(report.Warnings);

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"Workspace Antigravity siap di: [bold]{Markup.Escape(report.AntigravityProjectPath)}[/]");
        AnsiConsole.MarkupLine($"Buka folder tersebut di Antigravity, jalankan penilaian sesuai [bold]GRADING_PROMPT.md[/], lalu jalankan [bold]{Markup.Escape(ConsoleUi.ExeName)} review[/].");
        return 0;
    }
}
