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
        int? courseIdOverride)
    {
        if (courseIdOverride.HasValue)
        {
            return courses.FirstOrDefault(c => c.Id == courseIdOverride.Value);
        }

        var kelasNorm = kelas.Trim().ToUpperInvariant();
        var candidates = string.IsNullOrWhiteSpace(kelasNorm)
            ? courses
            : courses.Where(c =>
                c.FullName.Contains(kelasNorm, StringComparison.OrdinalIgnoreCase) ||
                c.ShortName.Contains(kelasNorm, StringComparison.OrdinalIgnoreCase))
              .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        var hintTokens = Tokenize($"{fileTitle} {tabName}")
            .Where(t => !string.Equals(t, kelasNorm, StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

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
