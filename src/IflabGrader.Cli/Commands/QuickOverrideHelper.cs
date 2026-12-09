using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace IflabGrader.Cli.Commands;

public static class QuickOverrideHelper
{
    public static async Task<bool> RunInteractiveOverrideAsync(
        IServiceProvider services,
        IReadOnlyList<string> batchIds,
        CancellationToken ct)
    {
        if (batchIds.Count == 0)
        {
            return false;
        }

        var wantEdit = AnsiConsole.Confirm("Ada nilai yang ingin dikoreksi manual sebelum lanjut ke Push?", defaultValue: false);
        if (!wantEdit)
        {
            return false;
        }

        var batchRepo = services.GetRequiredService<IGradingBatchRepository>();
        var settings = services.GetRequiredService<AppSettings>();
        var anyModified = false;

        while (!ct.IsCancellationRequested)
        {
            var entries = new List<(string BatchId, GradeDraftFile Draft, GradeDraftEntry Entry, string Label)>();
            foreach (var bid in batchIds)
            {
                var draft = await batchRepo.LoadGradeDraftAsync(bid, ct);
                foreach (var e in draft.Entries)
                {
                    if (e.WorkStatus is not (StudentWorkStatus.NeedsAiGrading or StudentWorkStatus.NeedsAutoZero or StudentWorkStatus.SyncToSheetOnly))
                    {
                        continue;
                    }

                    var npm = !string.IsNullOrWhiteSpace(e.SheetNpm) ? e.SheetNpm : (e.MoodleNpm ?? "-");
                    var scoreText = e.FinalScore?.ToString() ?? "-";
                    var label = Markup.Escape($"[{bid}] {npm} - {e.StudentName} (Final: {scoreText})");
                    entries.Add((bid, draft, e, label));
                }
            }

            if (entries.Count == 0)
            {
                break;
            }

            const string doneChoice = "Selesai koreksi manual";
            var choices = entries.Select(x => x.Label).Append(doneChoice).ToList();

            var selected = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("Pilih mahasiswa yang nilainya ingin diubah:")
                    .PageSize(12)
                    .HighlightStyle(new Style(Color.Cyan, decoration: Decoration.Bold))
                    .AddChoices(choices));

            if (selected == doneChoice)
            {
                break;
            }

            var target = entries.First(x => x.Label == selected);
            var minScore = Math.Min(settings.Grading.NonSubmissionScore, settings.Grading.MinScore);
            var maxScore = settings.Grading.MaxScore;

            var newScore = AnsiConsole.Prompt(
                new TextPrompt<int>($"Nilai akhir baru untuk [cyan]{Markup.Escape(target.Entry.StudentName)}[/] ({minScore}-{maxScore}):")
                    .DefaultValue(target.Entry.FinalScore ?? settings.Grading.MinScore)
                    .Validate(v => v >= minScore && v <= maxScore
                        ? ValidationResult.Success()
                        : ValidationResult.Error($"Nilai harus antara {minScore} sampai {maxScore}.")));

            var newReason = AnsiConsole.Prompt(
                new TextPrompt<string>("Alasan koreksi (kosongkan untuk pertahankan alasan lama):")
                    .AllowEmpty()).Trim();

            target.Entry.FinalScore = newScore;
            if (newScore == settings.Grading.NonSubmissionScore)
            {
                target.Entry.AutoZero = true;
            }
            else if (target.Entry.AutoZero)
            {
                target.Entry.AutoZero = false;
            }

            if (newScore > settings.Grading.PlagiarismScore && target.Entry.PlagiarismFlag)
            {
                var clearPlag = AnsiConsole.Confirm("Cabut flag plagiat untuk mahasiswa ini?", defaultValue: true);
                if (clearPlag)
                {
                    target.Entry.PlagiarismFlag = false;
                    target.Entry.PlagiarismPeers = [];
                }
            }

            if (!string.IsNullOrWhiteSpace(newReason))
            {
                target.Entry.Reason = newReason;
                target.Entry.Feedback = newReason;
            }

            await batchRepo.SaveGradeDraftAsync(target.BatchId, target.Draft, ct);
            anyModified = true;
            AnsiConsole.MarkupLine($"[green]Tersimpan:[/] {Markup.Escape(target.Entry.StudentName)} -> Final [cyan bold]{newScore}[/]");
        }

        return anyModified;
    }
}
