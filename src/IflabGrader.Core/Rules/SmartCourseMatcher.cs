using System.Text.RegularExpressions;
using IflabGrader.Core.Domain;

namespace IflabGrader.Core.Rules;

public static partial class SmartCourseMatcher
{
    [GeneratedRegex(@"[^a-z0-9\s]", RegexOptions.CultureInvariant)]
    private static partial Regex CleanRegex();

    public static CourseInfo? MatchCourse(
        string fileTitle,
        string tabName,
        string kelas,
        IReadOnlyList<CourseInfo> courses,
        int? courseIdOverride,
        string? courseNameHint = null,
        string? kelasHint = null)
    {
        if (courseIdOverride.HasValue)
        {
            return courses.FirstOrDefault(c => c.Id == courseIdOverride.Value);
        }

        // Priority 2: explicit CourseName / Kelas configured in appsettings.json
        var effectiveKelas = !string.IsNullOrWhiteSpace(kelasHint) ? kelasHint : kelas;
        var kelasNorm = effectiveKelas.Trim().ToUpperInvariant();
        var candidates = string.IsNullOrWhiteSpace(kelasNorm)
            ? courses
            : courses.Where(c =>
                c.FullName.Contains(kelasNorm, StringComparison.OrdinalIgnoreCase) ||
                c.ShortName.Contains(kelasNorm, StringComparison.OrdinalIgnoreCase))
              .ToList();

        if (!string.IsNullOrWhiteSpace(courseNameHint))
        {
            var hint = courseNameHint.Trim();
            var pool = candidates.Count > 0 ? candidates : courses;

            var exact = pool.FirstOrDefault(c =>
                c.FullName.Equals(hint, StringComparison.OrdinalIgnoreCase) ||
                c.ShortName.Equals(hint, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact;
            }

            var containsMatches = pool.Where(c =>
                c.FullName.Contains(hint, StringComparison.OrdinalIgnoreCase) ||
                c.ShortName.Contains(hint, StringComparison.OrdinalIgnoreCase)).ToList();
            if (containsMatches.Count == 1)
            {
                return containsMatches[0];
            }

            var hintTokensFromConfig = Tokenize(hint).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var scoredConfig = PickBestByTokens(containsMatches.Count > 0 ? containsMatches : pool, hintTokensFromConfig);
            if (scoredConfig is not null)
            {
                return scoredConfig;
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        // Priority 3: auto-detect from Drive file title + tab name
        var hintTokens = Tokenize($"{fileTitle} {tabName}")
            .Where(t => !string.Equals(t, kelasNorm, StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return PickBestByTokens(candidates, hintTokens);
    }

    private static CourseInfo? PickBestByTokens(IReadOnlyList<CourseInfo> candidates, HashSet<string> hintTokens)
    {
        CourseInfo? best = null;
        var bestScore = -1;

        foreach (var course in candidates)
        {
            var courseTokens = Tokenize($"{course.FullName} {course.ShortName} {course.Category}");
            var score = courseTokens.Count(hintTokens.Contains);
            if (score > bestScore || (score == bestScore && best is not null && course.Id > best.Id))
            {
                bestScore = score;
                best = course;
            }
        }

        return bestScore > 0 ? best : null;
    }

    private static IEnumerable<string> Tokenize(string input) =>
        CleanRegex()
            .Replace(input.ToLowerInvariant(), " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 2);
}
