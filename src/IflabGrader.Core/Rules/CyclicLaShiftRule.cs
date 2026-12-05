using IflabGrader.Core.Domain;

namespace IflabGrader.Core.Rules;

public static class CyclicLaShiftRule
{
    public static SheetColumnTarget GetTargetColumn(
        AssignmentKind kind,
        int meetingNumber,
        int? finalMeeting)
    {
        if (meetingNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(meetingNumber), "Meeting number must be positive.");
        }

        if (kind == AssignmentKind.Activity)
        {
            return new SheetColumnTarget(meetingNumber, "K");
        }

        if (finalMeeting.HasValue && meetingNumber == finalMeeting.Value)
        {
            return new SheetColumnTarget(1, "LA");
        }

        return new SheetColumnTarget(meetingNumber + 1, "LA");
    }

    public static string BuildCellKey(int meetingNumber, string subColumn) =>
        $"P{meetingNumber}_{subColumn.Trim().ToUpperInvariant()}";
}
