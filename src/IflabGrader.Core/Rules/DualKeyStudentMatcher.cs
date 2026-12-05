using System.Text.RegularExpressions;
using IflabGrader.Core.Domain;

namespace IflabGrader.Core.Rules;

public static partial class DualKeyStudentMatcher
{
    [GeneratedRegex(@"^\s*\d[A-Za-z]{2}\d{2}\s+", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingClassPrefixRegex();

    [GeneratedRegex(@"[^a-z0-9\s]", RegexOptions.CultureInvariant)]
    private static partial Regex NonAlphanumericRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();

    public static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var stripped = LeadingClassPrefixRegex().Replace(name.Trim(), string.Empty);
        var lower = stripped.ToLowerInvariant();
        var clean = NonAlphanumericRegex().Replace(lower, " ");
        return MultiSpaceRegex().Replace(clean, " ").Trim();
    }

    public static string ExtractNpmFromEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return string.Empty;
        }

        var at = email.IndexOf('@');
        return at > 0 ? email[..at].Trim() : email.Trim();
    }

    public static StudentMatchResult Match(
        StudentSheetRow row,
        IReadOnlyList<ParticipantInfo> participants)
    {
        var sheetNpm = row.Npm.Trim();
        var sheetNameNorm = NormalizeName(row.StudentName);

        var byNpm = string.IsNullOrWhiteSpace(sheetNpm)
            ? null
            : participants.FirstOrDefault(p => string.Equals(p.Npm.Trim(), sheetNpm, StringComparison.OrdinalIgnoreCase));

        var byName = FindBestNameMatch(sheetNameNorm, participants);

        if (byNpm is not null && byName is not null && byNpm.UserId == byName.UserId)
        {
            return new StudentMatchResult(MatchStatus.Verified, byNpm, sheetNpm, byNpm.Npm, null);
        }

        // Name wins when sheet NPM is corrupted/shifted (e.g. 3IA20 sheet)
        if (byName is not null)
        {
            var note = byNpm is not null
                ? $"Sheet NPM '{sheetNpm}' belongs to Moodle user '{byNpm.FullName}', but Name matches '{byName.FullName}' (NPM '{byName.Npm}')."
                : $"Sheet NPM '{sheetNpm}' not found in Moodle, but Name matches '{byName.FullName}' (NPM '{byName.Npm}').";

            return new StudentMatchResult(MatchStatus.NpmMismatchWarning, byName, sheetNpm, byName.Npm, note);
        }

        if (byNpm is not null)
        {
            var note = $"NPM '{sheetNpm}' matches Moodle user '{byNpm.FullName}', but sheet name '{row.StudentName}' differs.";
            return new StudentMatchResult(MatchStatus.NameMismatchWarning, byNpm, sheetNpm, byNpm.Npm, note);
        }

        return new StudentMatchResult(
            MatchStatus.Unmatched,
            null,
            sheetNpm,
            null,
            $"No Moodle participant matched NPM '{sheetNpm}' or name '{row.StudentName}'.");
    }

    private static ParticipantInfo? FindBestNameMatch(
        string sheetNameNorm,
        IReadOnlyList<ParticipantInfo> participants)
    {
        if (string.IsNullOrWhiteSpace(sheetNameNorm))
        {
            return null;
        }

        var exact = participants.FirstOrDefault(p =>
            string.Equals(NormalizeName(p.FullName), sheetNameNorm, StringComparison.Ordinal));
        if (exact is not null)
        {
            return exact;
        }

        var sheetTokens = sheetNameNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        ParticipantInfo? best = null;
        double bestScore = 0;

        foreach (var p in participants)
        {
            var pNorm = NormalizeName(p.FullName);
            if (string.IsNullOrWhiteSpace(pNorm))
            {
                continue;
            }

            if (pNorm.StartsWith(sheetNameNorm, StringComparison.Ordinal) ||
                sheetNameNorm.StartsWith(pNorm, StringComparison.Ordinal))
            {
                return p;
            }

            var pTokens = pNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var overlap = sheetTokens.Intersect(pTokens, StringComparer.Ordinal).Count();
            var union = sheetTokens.Union(pTokens, StringComparer.Ordinal).Count();
            var score = union == 0 ? 0 : (double)overlap / union;

            if (score >= 0.75 && score > bestScore)
            {
                bestScore = score;
                best = p;
            }
        }

        return best;
    }
}
