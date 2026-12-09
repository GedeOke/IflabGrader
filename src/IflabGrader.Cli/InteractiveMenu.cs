using System.Diagnostics;
using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace IflabGrader.Cli;

public static class InteractiveMenu
{
    private enum MenuAction
    {
        GroupHeader,
        Auto,
        Backup,
        Scan,
        Fetch,
        Review,
        Summary,
        PushDryRun,
        PushApply,
        Clean,
        OpenWorkspace,
        Exit
    }

    private sealed record MenuItem(MenuAction Action, string Label);

    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct = default)
    {
        var settings = services.GetRequiredService<AppSettings>();
        var workspacePath = Path.Combine(settings.Antigravity.WorkspaceRoot, settings.Antigravity.ProjectName);

        while (!ct.IsCancellationRequested)
        {
            ConsoleUi.RenderHeader("menu", settings.Assistant.Name, $"{settings.Spreadsheets.Count} spreadsheet | Project: {settings.Antigravity.ProjectName}", showLogo: true);

            var prompt = new SelectionPrompt<MenuItem>()
                .Title("Pilih menu proses (panah atas/bawah lalu Enter):")
                .PageSize(16)
                .HighlightStyle(ConsoleUi.HighlightStyle)
                .UseConverter(item => item.Action == MenuAction.GroupHeader
                    ? $"[grey bold]{Markup.Escape(item.Label)}[/]"
                    : Markup.Escape(item.Label));

            prompt.AddChoiceGroup(
                new MenuItem(MenuAction.GroupHeader, "Pipeline Utama"),
                [
                    new MenuItem(MenuAction.Auto, "Auto (1-Klik: Scan -> Fetch -> AI -> Review -> Summary -> Push)"),
                    new MenuItem(MenuAction.Backup, "Backup Asisten (bantu nilai asisten lain)")
                ]);

            prompt.AddChoiceGroup(
                new MenuItem(MenuAction.GroupHeader, "Langkah Manual"),
                [
                    new MenuItem(MenuAction.Scan, "Scan antrean penilaian & deadline"),
                    new MenuItem(MenuAction.Fetch, "Fetch PDF submission & soal"),
                    new MenuItem(MenuAction.Review, "Review & validasi draft nilai"),
                    new MenuItem(MenuAction.Summary, "Summary penilaian (bolos, telat, plagiat, nilai & alasan)"),
                    new MenuItem(MenuAction.PushDryRun, "Push nilai (Dry-Run / simulasi)"),
                    new MenuItem(MenuAction.PushApply, "Push nilai (Apply / kirim nyata ke Moodle & Sheet)")
                ]);

            prompt.AddChoiceGroup(
                new MenuItem(MenuAction.GroupHeader, "Workspace"),
                [
                    new MenuItem(MenuAction.Clean, "Clean / arsipkan batch yang sudah di-push"),
                    new MenuItem(MenuAction.OpenWorkspace, "Buka folder workspace Antigravity"),
                    new MenuItem(MenuAction.Exit, "Keluar")
                ]);

            var choice = AnsiConsole.Prompt(prompt);
            if (choice.Action == MenuAction.Exit)
            {
                return 0;
            }

            try
            {
                switch (choice.Action)
                {
                    case MenuAction.Auto:
                    {
                        var courseId = AskOptionalInt("Filter Course ID (kosongkan untuk semua):");
                        var meeting = AskOptionalInt("Filter Pertemuan ke- (kosongkan untuk semua):");
                        var allowMismatch = AnsiConsole.Confirm("Izinkan baris dengan warning NPM mismatch?", defaultValue: false);
                        await Commands.AutoCommand.ExecuteAsync(services, courseId, meeting, allowMismatch, ct, showLogo: false);
                        break;
                    }
                    case MenuAction.Backup:
                        await Commands.BackupCommand.RunInteractiveAsync(services, ct, showLogo: false);
                        break;
                    case MenuAction.Scan:
                    {
                        var courseId = AskOptionalInt("Filter Course ID (kosongkan untuk semua):");
                        var meeting = AskOptionalInt("Filter Pertemuan ke- (kosongkan untuk semua):");
                        await Commands.ScanCommand.ExecuteAsync(services, courseId, meeting, ct, showLogo: false);
                        break;
                    }
                    case MenuAction.Fetch:
                    {
                        var courseId = AskOptionalInt("Filter Course ID (kosongkan untuk semua):");
                        var meeting = AskOptionalInt("Filter Pertemuan ke- (kosongkan untuk semua):");
                        await Commands.FetchCommand.ExecuteAsync(services, courseId, meeting, ct, showLogo: false);
                        break;
                    }
                    case MenuAction.Review:
                    {
                        var batchId = AskOptionalString("Filter Batch ID (kosongkan untuk semua):");
                        var allowMismatch = AnsiConsole.Confirm("Izinkan baris dengan warning NPM mismatch?", defaultValue: false);
                        await Commands.ReviewCommand.ExecuteAsync(services, batchId, allowMismatch, ct, showHeader: true, showLogo: false);
                        break;
                    }
                    case MenuAction.Summary:
                    {
                        var batchId = AskOptionalString("Filter Batch ID (kosongkan untuk semua):");
                        await Commands.SummaryCommand.ExecuteAsync(services, batchId, ct, showLogo: false);
                        break;
                    }
                    case MenuAction.PushDryRun:
                    {
                        var batchId = AskOptionalString("Filter Batch ID (kosongkan untuk semua):");
                        var allowMismatch = AnsiConsole.Confirm("Izinkan baris dengan warning NPM mismatch?", defaultValue: false);
                        await Commands.PushCommand.ExecuteAsync(services, new PushOptions(BatchId: batchId, Apply: false, AllowNpmMismatch: allowMismatch), ct, showHeader: true, showLogo: false);
                        break;
                    }
                    case MenuAction.PushApply:
                    {
                        var batchId = AskOptionalString("Filter Batch ID (kosongkan untuk semua):");
                        var allowMismatch = AnsiConsole.Confirm("Izinkan baris dengan warning NPM mismatch?", defaultValue: false);
                        var confirm = AnsiConsole.Confirm("[yellow]Konfirmasi: kirim nilai nyata ke Moodle dan spreadsheet sekarang?[/]", defaultValue: false);
                        if (!confirm)
                        {
                            AnsiConsole.MarkupLine("[grey]Push dibatalkan oleh pengguna.[/]");
                        }
                        else
                        {
                            await Commands.PushCommand.ExecuteAsync(services, new PushOptions(BatchId: batchId, Apply: true, AllowNpmMismatch: allowMismatch), ct, showHeader: true, showLogo: false);
                        }
                        break;
                    }
                    case MenuAction.Clean:
                    {
                        var includeAll = AnsiConsole.Confirm("Arsipkan semua batch termasuk yang belum di-push?", defaultValue: false);
                        await Commands.CleanCommand.ExecuteAsync(services, apply: false, includeAll: includeAll, ct, showLogo: false);
                        var confirm = AnsiConsole.Confirm("[yellow]Pindahkan batch tersebut ke folder archive/ sekarang?[/]", defaultValue: false);
                        if (confirm)
                        {
                            await Commands.CleanCommand.ExecuteAsync(services, apply: true, includeAll: includeAll, ct, showLogo: false);
                        }
                        else
                        {
                            AnsiConsole.MarkupLine("[grey]Arsip dibatalkan oleh pengguna.[/]");
                        }
                        break;
                    }
                    case MenuAction.OpenWorkspace:
                        Directory.CreateDirectory(workspacePath);
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "explorer.exe",
                            Arguments = $"\"{workspacePath}\"",
                            UseShellExecute = true
                        });
                        AnsiConsole.MarkupLine($"Membuka folder: [bold]{Markup.Escape(workspacePath)}[/]");
                        break;
                }
            }
            catch (Exception ex)
            {
                ConsoleUi.RenderErrorState(
                    "Gagal Menjalankan Tindakan",
                    ex.Message,
                    "Periksa logs/app-YYYY-MM-DD.log dan logs/api-YYYY-MM-DD.log.");
            }

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[grey]Tekan Enter untuk kembali ke menu...[/]");
            Console.ReadLine();
        }

        return 0;
    }

    private static int? AskOptionalInt(string prompt)
    {
        var raw = AnsiConsole.Prompt(new TextPrompt<string>(prompt).AllowEmpty());
        return int.TryParse(raw.Trim(), out var val) ? val : null;
    }

    private static string? AskOptionalString(string prompt)
    {
        var raw = AnsiConsole.Prompt(new TextPrompt<string>(prompt).AllowEmpty()).Trim();
        return string.IsNullOrWhiteSpace(raw) ? null : raw;
    }
}
