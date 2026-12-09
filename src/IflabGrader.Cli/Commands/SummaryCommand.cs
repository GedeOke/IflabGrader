using System.CommandLine;
using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace IflabGrader.Cli.Commands;

public static class SummaryCommand
{
    public static Command Build(IServiceProvider services)
    {
        var batchOpt = new Option<string?>("--batch") { Description = "Nama batch tertentu (kosongkan untuk semua batch)." };

        var cmd = new Command("summary", "Tampilkan ringkasan penilaian (tidak mengumpulkan, terlambat, plagiat, nilai, dan alasan lengkap).");
        cmd.Options.Add(batchOpt);

        cmd.SetAction(async (parseResult, ct) =>
            await ExecuteAsync(services, parseResult.GetValue(batchOpt), ct));

        return cmd;
    }

    public static async Task<int> ExecuteAsync(IServiceProvider services, string? batchId, CancellationToken ct, bool showLogo = true)
    {
        var settings = services.GetRequiredService<AppSettings>();
        ConsoleUi.RenderHeader("summary", settings.Assistant.Name, $"Ringkasan Penilaian | Project: {settings.Antigravity.ProjectName}", showLogo: showLogo);
        await RenderSummaryAsync(services, batchId, null, ct);
        return 0;
    }

    public static async Task RenderSummaryAsync(
        IServiceProvider services,
        string? batchId,
        IReadOnlyList<string>? batchIdsFilter,
        CancellationToken ct)
    {
        var summarySvc = services.GetRequiredService<SummaryService>();
        var report = await summarySvc.BuildSummaryAsync(batchId, batchIdsFilter, writeMarkdownFile: true, ct);

        if (report.BatchCount == 0)
        {
            ConsoleUi.RenderEmptyState(
                "Belum ada folder batch lokal di workspace Antigravity.",
                $"Jalankan {ConsoleUi.ExeName} fetch atau auto terlebih dahulu.");
            return;
        }

        // Overview bar
        var overviewPanel = new Panel(
            $"Batch: [bold]{report.BatchCount}[/]   |   " +
            $"Total Entry: [bold]{report.TotalStudents}[/]   |   " +
            $"Tidak Mengumpulkan: [yellow bold]{report.NonSubmitters.Count}[/]   |   " +
            $"Terlambat: [yellow bold]{report.LateSubmissions.Count}[/]   |   " +
            $"Plagiat: [red bold]{report.PlagiarismCases.Count}[/]")
        {
            Header = new PanelHeader(" Ringkasan Eksekutif Penilaian "),
            Border = BoxBorder.Rounded,
            BorderStyle = new Style(Color.Grey)
        };
        AnsiConsole.Write(overviewPanel);
        AnsiConsole.WriteLine();

        // 1. Non-submitters
        AnsiConsole.MarkupLine("[yellow bold]1. Tidak Mengumpulkan (Nilai 0)[/]");
        if (report.NonSubmitters.Count == 0)
        {
            AnsiConsole.MarkupLine("[green]   Semua mahasiswa mengumpulkan tugas.[/]");
        }
        else
        {
            var t = new Table().Border(TableBorder.Rounded)
                .AddColumn("Batch")
                .AddColumn("NPM")
                .AddColumn("Nama")
                .AddColumn("Nilai")
                .AddColumn("Alasan");

            foreach (var item in report.NonSubmitters)
            {
                t.AddRow(
                    Markup.Escape(item.BatchId),
                    Markup.Escape(item.Npm),
                    Markup.Escape(item.StudentName),
                    $"[yellow bold]{item.FinalScore?.ToString() ?? "0"}[/]",
                    Markup.Escape(SummaryService.CombineExplanation(item)));
            }

            AnsiConsole.Write(t);
        }
        AnsiConsole.WriteLine();

        // 2. Late submissions
        AnsiConsole.MarkupLine("[yellow bold]2. Pengumpulan Terlambat (Late)[/]");
        if (report.LateSubmissions.Count == 0)
        {
            AnsiConsole.MarkupLine("[green]   Tidak ada pengumpulan terlambat.[/]");
        }
        else
        {
            var t = new Table().Border(TableBorder.Rounded)
                .AddColumn("Batch")
                .AddColumn("NPM")
                .AddColumn("Nama")
                .AddColumn("Durasi Telat")
                .AddColumn("Raw -> Final")
                .AddColumn("Alasan");

            foreach (var item in report.LateSubmissions)
            {
                t.AddRow(
                    Markup.Escape(item.BatchId),
                    Markup.Escape(item.Npm),
                    Markup.Escape(item.StudentName),
                    Markup.Escape(item.LateBy ?? "-"),
                    $"{item.RawScore?.ToString() ?? "-"} -> [yellow bold]{item.FinalScore?.ToString() ?? "-"}[/]",
                    Markup.Escape(SummaryService.CombineExplanation(item)));
            }

            AnsiConsole.Write(t);
        }
        AnsiConsole.WriteLine();

        // 3. Plagiarism cases
        AnsiConsole.MarkupLine("[red bold]3. Terindikasi Plagiat[/]");
        if (report.PlagiarismCases.Count == 0)
        {
            AnsiConsole.MarkupLine("[green]   Tidak ada indikasi plagiat.[/]");
        }
        else
        {
            var t = new Table().Border(TableBorder.Rounded)
                .AddColumn("Batch")
                .AddColumn("NPM")
                .AddColumn("Nama")
                .AddColumn("Pasangan Plagiat")
                .AddColumn("Final")
                .AddColumn("Alasan");

            foreach (var item in report.PlagiarismCases)
            {
                var peers = item.PlagiarismPeers.Count > 0 ? string.Join(", ", item.PlagiarismPeers) : "-";
                t.AddRow(
                    Markup.Escape(item.BatchId),
                    Markup.Escape(item.Npm),
                    Markup.Escape(item.StudentName),
                    $"[red]{Markup.Escape(peers)}[/]",
                    $"[red bold]{item.FinalScore?.ToString() ?? "-"}[/]",
                    Markup.Escape(SummaryService.CombineExplanation(item)));
            }

            AnsiConsole.Write(t);
        }
        AnsiConsole.WriteLine();

        // 4. All grades & full reasons
        AnsiConsole.MarkupLine("[bold]4. Rincian Semua Nilai & Alasan Lengkap[/]");
        var allTable = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey)
            .AddColumn("Batch")
            .AddColumn("NPM")
            .AddColumn("Nama")
            .AddColumn("Raw")
            .AddColumn("Final")
            .AddColumn("Status")
            .AddColumn("Alasan & Feedback");

        foreach (var item in report.AllItems)
        {
            var statusTag = item.AutoZero
                ? "[yellow]Tidak Kumpul[/]"
                : item.PlagiarismFlag
                    ? "[red]Plagiat[/]"
                    : item.IsLate
                        ? "[yellow]Terlambat[/]"
                        : "[green]Normal[/]";

            var finalMarkup = item.FinalScore.HasValue
                ? (item.PlagiarismFlag ? $"[red bold]{item.FinalScore}[/]" : item.AutoZero ? $"[yellow bold]{item.FinalScore}[/]" : $"[green bold]{item.FinalScore}[/]")
                : "[grey]-[/]";

            allTable.AddRow(
                Markup.Escape(item.BatchId),
                Markup.Escape(item.Npm),
                Markup.Escape(item.StudentName),
                item.RawScore?.ToString() ?? "-",
                finalMarkup,
                statusTag,
                Markup.Escape(SummaryService.CombineExplanation(item)));
        }

        AnsiConsole.Write(allTable);

        if (!string.IsNullOrWhiteSpace(report.SavedMarkdownPath))
        {
            AnsiConsole.MarkupLine($"[grey]Ringkasan lengkap juga disimpan ke:[/] [bold]{Markup.Escape(report.SavedMarkdownPath)}[/]");
        }

        AnsiConsole.WriteLine();
    }
}
