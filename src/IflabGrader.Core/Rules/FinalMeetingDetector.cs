using IflabGrader.Core.Domain;

namespace IflabGrader.Core.Rules;

public static class FinalMeetingDetector
{
    public static int? DetectFinalMeeting(IReadOnlyList<CourseSection> sections, int? overrideTotal)
    {
        if (overrideTotal is > 0)
        {
            return overrideTotal.Value;
        }

        var ujianSection = sections
            .Where(s => ModuleClassifier.IsUjianSection(s.Title))
            .OrderBy(s => s.Number)
            .FirstOrDefault();

        if (ujianSection is null)
        {
            return null;
        }

        var meetingNumbers = sections
            .Where(s => s.Number > 0 && s.Number < ujianSection.Number && !ModuleClassifier.IsUjianSection(s.Title))
            .Select(s => s.Number)
            .ToList();

        return meetingNumbers.Count > 0 ? meetingNumbers.Max() : null;
    }
}
