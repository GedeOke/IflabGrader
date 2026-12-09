using System.CommandLine;
using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace IflabGrader.Cli.Commands;

public static class ReviewCommand
{
    public static Command Build(IServiceProvider services)
    {
        var batchOpt = new Option<string?>("--batch") { Description = "Nama batch tertentu (kosongkan untuk semua batch)." };
        var allowMismatchOpt = new Option<bool>("--allow-npm-mismatch") { Description = "Izinkan baris dengan warning mismatch NPM." };

        var cmd = new Command("review", "Validasi dan tampilkan tabel nilai draft hasil penilaian Antigravity.");
        cmd.Options.Add(batchOpt);
        cmd.Options.Add(allowMismatchOpt);

        cmd.SetAction(async (parseResult, ct) =>
            await ExecuteAsync(services, parseResult.GetValue(batchOpt), parseResult.GetValue(allowMismatchOpt), ct));

        return cmd;
    }

    public static async Task<int> ExecuteAsync(
        IServiceProvider services,
        string? batchId,
        bool allowMismatch,
        CancellationToken ct,
        bool showHeader = true,
        bool showLogo = true)
    {
        var settings = services.GetRequiredService<AppSettings>();
        var reviewSvc = services.GetRequiredService<ReviewService>();

        if (showHeader)
        {
            ConsoleUi.RenderHeader("review", settings.Assistant.Name, $"Project: {settings.Antigravity.ProjectName}", showLogo: showLogo);
        }

        var batches = await reviewSvc.ReviewAsync(batchId, allowMismatch, ct);
        if (batches.Count == 0)
        {
            ConsoleUi.RenderEmptyState(
                "Belum ada folder batch lokal di workspace Antigravity.",
                $"Jalankan {ConsoleUi.ExeName} fetch terlebih dahulu.");
            return 0;
        }

        var hasBlocking = false;
        foreach (var b in batches)
        {
            AnsiConsole.MarkupLine($"[bold]{Markup.Escape(b.Manifest.BatchId)}[/] [grey]({Markup.Escape(b.Manifest.AssignmentTitle)} | Target: P{b.Manifest.TargetSheetMeeting}/{b.Manifest.TargetSheetSubColumn})[/]");

            var table = new Table()
                .Border(TableBorder.Rounded)
                .BorderColor(Color.Grey)
                .AddColumn("NPM")
                .AddColumn("Nama")
                .AddColumn("Match")
                .AddColumn("Status")
                .AddColumn("Raw")
                .AddColumn("Telat")
                .AddColumn("Plagiat")
                .AddColumn("Final")
                .AddColumn("Sel")
                .AddColumn("Feedback");

            foreach (var e in b.Draft.Entries)
            {
                var finalText = e.FinalScore.HasValue
                    ? (e.PlagiarismFlag ? $"[red bold]{e.FinalScore}[/]" : $"[green bold]{e.FinalScore}[/]")
                    : "[grey]-[/]";
                var peers = e.PlagiarismPeers ?? [];
                var feedback = e.Feedback ?? string.Empty;
                var plagText = e.PlagiarismFlag
                    ? $"[red]YA ({Markup.Escape(string.Join(",", peers))})[/]"
                    : "[grey]Tidak[/]";

                table.AddRow(
                    Markup.Escape(e.SheetNpm ?? string.Empty),
                    Markup.Escape(e.StudentName ?? string.Empty),
                    ConsoleUi.FormatMatchStatus(e.MatchStatus),
                    ConsoleUi.FormatWorkStatus(e.WorkStatus),
                    e.RawScore?.ToString() ?? "-",
                    e.IsLate ? "[yellow]Ya[/]" : "[grey]Tidak[/]",
                    plagText,
                    finalText,
                    Markup.Escape(e.TargetCellA1 ?? string.Empty),
                    Markup.Escape(feedback.Length > 45 ? feedback[..45] + "..." : feedback));
            }

            AnsiConsole.Write(table);

            if (!b.Validation.IsValid)
            {
                hasBlocking = true;
                ConsoleUi.RenderWarnings(b.Validation.Issues.Select(i => $"[{i.StudentNpm}] {i.StudentName}: {i.Message}").ToList());
            }
            else
            {
                AnsiConsole.MarkupLine("[green]Validasi lulus. Siap untuk dry-run push.[/]");
            }

            AnsiConsole.WriteLine();
        }

        if (showHeader)
        {
            AnsiConsole.MarkupLine(hasBlocking
                ? "[yellow]Selesaikan temuan validasi di grades-draft.json sebelum menjalankan push.[/]"
                : $"Langkah berikutnya: [bold]{Markup.Escape(ConsoleUi.ExeName)} push[/] (dry-run) lalu [bold]{Markup.Escape(ConsoleUi.ExeName)} push --apply[/]");
        }

        return hasBlocking ? 1 : 0;
    }
}
