using System.CommandLine;
using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace IflabGrader.Cli.Commands;

public static class CleanCommand
{
    public static Command Build(IServiceProvider services)
    {
        var applyOpt = new Option<bool>("--apply") { Description = "Pindahkan batch secara nyata ke folder archive/ (default: dry-run)." };
        var allOpt = new Option<bool>("--all") { Description = "Arsipkan semua batch termasuk yang belum di-push." };

        var cmd = new Command("clean", "Arsipkan batch yang sudah selesai di-push ke folder archive/ (default: dry-run).");
        cmd.Options.Add(applyOpt);
        cmd.Options.Add(allOpt);

        cmd.SetAction(async (parseResult, ct) =>
            await ExecuteAsync(
                services,
                parseResult.GetValue(applyOpt),
                parseResult.GetValue(allOpt),
                ct));

        return cmd;
    }

    public static async Task<int> ExecuteAsync(
        IServiceProvider services,
        bool apply,
        bool includeAll,
        CancellationToken ct,
        bool showLogo = true)
    {
        var settings = services.GetRequiredService<AppSettings>();
        var cleanSvc = services.GetRequiredService<CleanService>();

        var modeLabel = apply ? "APPLY" : "DRY-RUN";
        ConsoleUi.RenderHeader("clean", settings.Assistant.Name, $"Mode: {modeLabel} | Project: {settings.Antigravity.ProjectName}", showLogo: showLogo);

        var report = await cleanSvc.CleanAsync(dryRun: !apply, includeAll: includeAll, ct: ct);

        if (report.Items.Count == 0)
        {
            ConsoleUi.RenderEmptyState(
                "Tidak ada batch di folder batches/.",
                "Workspace sudah bersih.");
            return 0;
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey)
            .AddColumn("Batch ID")
            .AddColumn("Pushed")
            .AddColumn("Status");

        foreach (var item in report.Items)
        {
            var statusMarkup = item.Action switch
            {
                "Archived" => $"[green]Archived[/] -> [grey]{Markup.Escape(item.ArchivePath ?? string.Empty)}[/]",
                "WouldArchive" => "[bold]Siap diarsipkan (dry-run)[/]",
                _ => $"[yellow]{Markup.Escape(item.Action)}[/]"
            };

            table.AddRow(
                Markup.Escape(item.BatchId),
                $"{item.PushedEntries}/{item.ActionableEntries}",
                statusMarkup);
        }

        AnsiConsole.Write(table);

        var archivedCount = report.Items.Count(i => i.Action is "Archived" or "WouldArchive");
        if (!apply && archivedCount > 0)
        {
            AnsiConsole.MarkupLine($"[grey]Dry-run: {archivedCount} batch siap dipindahkan ke archive/. Jalankan dengan --apply untuk mengeksekusi.[/]");
        }
        else if (apply)
        {
            AnsiConsole.MarkupLine($"[green]Selesai:[/] {archivedCount} batch dipindahkan ke folder [bold]archive/[/].");
        }

        return 0;
    }
}
