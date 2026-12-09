using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;

namespace IflabGrader.Core.Rules;

public static class CoreGradeDraftValidator
{
    public static DraftValidationResult Validate(
        BatchManifest manifest,
        GradeDraftFile draft,
        GradingSettings settings,
        bool allowNpmMismatch)
    {
        var issues = new List<ValidationIssue>();

        if (!string.Equals(manifest.BatchId, draft.BatchId, StringComparison.Ordinal))
        {
            issues.Add(new ValidationIssue("*", "*", $"BatchId mismatch: manifest='{manifest.BatchId}', draft='{draft.BatchId}'.", true));
        }

        var manifestByRow = manifest.Students.ToDictionary(s => s.SheetRow);

        foreach (var entry in draft.Entries)
        {
            if (manifestByRow.Count > 0)
            {
                if (!manifestByRow.TryGetValue(entry.SheetRow, out var expected))
                {
                    issues.Add(new ValidationIssue(entry.SheetNpm, entry.StudentName, $"SheetRow {entry.SheetRow} does not exist in batch-manifest.json (possible draft tampering).", true));
                    continue;
                }

                if (expected.UserId != entry.UserId
                    || !string.Equals(expected.TargetCellA1, entry.TargetCellA1, StringComparison.OrdinalIgnoreCase)
                    || expected.TargetColumnIndex != entry.TargetColumnIndex)
                {
                    issues.Add(new ValidationIssue(entry.SheetNpm, entry.StudentName, $"Draft identity/target cell was modified (expected userId={expected.UserId}, cell={expected.TargetCellA1}; got userId={entry.UserId}, cell={entry.TargetCellA1}).", true));
                    continue;
                }
            }

            if (entry.WorkStatus is StudentWorkStatus.AlreadyGraded or StudentWorkStatus.AwaitingDeadline)
            {
                continue;
            }

            if (entry.WorkStatus == StudentWorkStatus.ConflictSheetOnly)
            {
                issues.Add(new ValidationIssue(entry.SheetNpm, entry.StudentName, "Sheet already has a non-zero grade while Moodle is ungraded (conflict).", true));
                continue;
            }

            if (entry.MatchStatus == MatchStatus.Unmatched || !entry.UserId.HasValue)
            {
                issues.Add(new ValidationIssue(entry.SheetNpm, entry.StudentName, "Student is unmatched in Moodle.", true));
                continue;
            }

            if (entry.MatchStatus is MatchStatus.NpmMismatchWarning or MatchStatus.NameMismatchWarning
                && !entry.MismatchConfirmed
                && !allowNpmMismatch)
            {
                issues.Add(new ValidationIssue(
                    entry.SheetNpm,
                    entry.StudentName,
                    $"Identity mismatch ({entry.MatchStatus}: sheet={entry.SheetNpm}, moodle={entry.MoodleNpm}). Set mismatchConfirmed=true or pass --allow-npm-mismatch.",
                    true));
            }

            if (!entry.FinalScore.HasValue)
            {
                issues.Add(new ValidationIssue(entry.SheetNpm, entry.StudentName, "FinalScore is null (not graded yet).", true));
                continue;
            }

            var score = entry.FinalScore.Value;
            if (entry.AutoZero)
            {
                if (score != settings.NonSubmissionScore)
                {
                    issues.Add(new ValidationIssue(entry.SheetNpm, entry.StudentName, $"AutoZero entry must have FinalScore={settings.NonSubmissionScore}, got {score}.", true));
                }
            }
            else if (score < settings.MinScore || score > settings.MaxScore)
            {
                issues.Add(new ValidationIssue(entry.SheetNpm, entry.StudentName, $"FinalScore {score} is out of range [{settings.MinScore}..{settings.MaxScore}].", true));
            }

            if (entry.PlagiarismFlag && score != settings.PlagiarismScore)
            {
                issues.Add(new ValidationIssue(entry.SheetNpm, entry.StudentName, $"PlagiarismFlag is true, so FinalScore must be {settings.PlagiarismScore}, got {score}.", true));
            }
        }

        return new DraftValidationResult(!issues.Any(i => i.IsBlocking), issues);
    }
}
