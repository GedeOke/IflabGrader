using System.Diagnostics;
using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace IflabGrader.Cli;

public static class InteractiveMenu
{
    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct = default)
    {
        var settings = services.GetRequiredService<AppSettings>();
        var workspacePath = Path.Combine(settings.Antigravity.WorkspaceRoot, settings.Antigravity.ProjectName);

        while (!ct.IsCancellationRequested)
        {
            ConsoleUi.RenderHeader("menu", settings.Assistant.Name, $"{settings.Spreadsheets.Count} spreadsheet | Project: {settings.Antigravity.ProjectName}");

            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("Pilih menu proses (gunakan panah atas/bawah dan Enter):")
                    .HighlightStyle(new Style(Color.Cyan, decoration: Decoration.Bold))
                    .AddChoices(
                        "1. AUTO (1-Klik: Scan -> Fetch -> Antigravity -> Review -> Push)",
                        "2. Scan antrean penilaian (Moodle & Spreadsheet)",
                        "3. Fetch PDF submission & buat batch Antigravity",
                        "4. Review draft nilai hasil Antigravity",
                        "5. Summary penilaian (bolos, telat, plagiat, nilai & alasan)",
                        "6. Push nilai (Dry-Run / simulasi)",
                        "7. Push nilai (Apply / kirim nyata ke Moodle & Sheet)",
                        "8. Clean / arsipkan batch yang sudah di-push",
                        "9. BACKUP Asisten (bantu nilai asisten lain)",
                        "10. Buka folder workspace Antigravity",
                        "11. Keluar"));

            if (choice.StartsWith("11.", StringComparison.Ordinal))
            {
                return 0;
            }

            try
            {
                if (choice.StartsWith("1.", StringComparison.Ordinal))
                {
                    var courseId = AskOptionalInt("Filter Course ID (kosongkan untuk semua):");
                    var meeting = AskOptionalInt("Filter Pertemuan ke- (kosongkan untuk semua):");
                    var allowMismatch = AnsiConsole.Confirm("Izinkan baris dengan warning NPM mismatch?", defaultValue: false);
                    await Commands.AutoCommand.ExecuteAsync(services, courseId, meeting, allowMismatch, ct);
                }
                else if (choice.StartsWith("2.", StringComparison.Ordinal))
                {
                    var courseId = AskOptionalInt("Filter Course ID (kosongkan untuk semua):");
                    var meeting = AskOptionalInt("Filter Pertemuan ke- (kosongkan untuk semua):");
                    await Commands.ScanCommand.ExecuteAsync(services, courseId, meeting, ct);
                }
                else if (choice.StartsWith("3.", StringComparison.Ordinal))
                {
                    var courseId = AskOptionalInt("Filter Course ID (kosongkan untuk semua):");
                    var meeting = AskOptionalInt("Filter Pertemuan ke- (kosongkan untuk semua):");
                    await Commands.FetchCommand.ExecuteAsync(services, courseId, meeting, ct);
                }
                else if (choice.StartsWith("4.", StringComparison.Ordinal))
                {
                    var batchId = AskOptionalString("Filter Batch ID (kosongkan untuk semua):");
                    var allowMismatch = AnsiConsole.Confirm("Izinkan baris dengan warning NPM mismatch?", defaultValue: false);
                    await Commands.ReviewCommand.ExecuteAsync(services, batchId, allowMismatch, ct);
                }
                else if (choice.StartsWith("5.", StringComparison.Ordinal))
                {
                    var batchId = AskOptionalString("Filter Batch ID (kosongkan untuk semua):");
                    await Commands.SummaryCommand.ExecuteAsync(services, batchId, ct);
                }
                else if (choice.StartsWith("6.", StringComparison.Ordinal))
                {
                    var batchId = AskOptionalString("Filter Batch ID (kosongkan untuk semua):");
                    var allowMismatch = AnsiConsole.Confirm("Izinkan baris dengan warning NPM mismatch?", defaultValue: false);
                    await Commands.PushCommand.ExecuteAsync(services, new PushOptions(BatchId: batchId, Apply: false, AllowNpmMismatch: allowMismatch), ct);
                }
                else if (choice.StartsWith("7.", StringComparison.Ordinal))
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
                        await Commands.PushCommand.ExecuteAsync(services, new PushOptions(BatchId: batchId, Apply: true, AllowNpmMismatch: allowMismatch), ct);
                    }
                }
                else if (choice.StartsWith("8.", StringComparison.Ordinal))
                {
                    var includeAll = AnsiConsole.Confirm("Arsipkan semua batch termasuk yang belum di-push?", defaultValue: false);
                    await Commands.CleanCommand.ExecuteAsync(services, apply: false, includeAll: includeAll, ct);
                    var confirm = AnsiConsole.Confirm("[yellow]Pindahkan batch tersebut ke folder archive/ sekarang?[/]", defaultValue: false);
                    if (confirm)
                    {
                        await Commands.CleanCommand.ExecuteAsync(services, apply: true, includeAll: includeAll, ct);
                    }
                    else
                    {
                        AnsiConsole.MarkupLine("[grey]Arsip dibatalkan oleh pengguna.[/]");
                    }
                }
                else if (choice.StartsWith("9.", StringComparison.Ordinal))
                {
                    await Commands.BackupCommand.RunInteractiveAsync(services, ct);
                }
                else if (choice.StartsWith("10.", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(workspacePath);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{workspacePath}\"",
                        UseShellExecute = true
                    });
                    AnsiConsole.MarkupLine($"Membuka folder: [cyan]{Markup.Escape(workspacePath)}[/]");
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
