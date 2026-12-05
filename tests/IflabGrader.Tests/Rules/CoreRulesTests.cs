using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Rules;

namespace IflabGrader.Tests.Rules;

public sealed class CoreRulesTests
{
    [Theory]
    [InlineData("Activity 1", AssignmentKind.Activity)]
    [InlineData("Activity Pert 1", AssignmentKind.Activity)]
    [InlineData("Activity Pertemuan 1 | Algoritma Greedy", AssignmentKind.Activity)]
    [InlineData("ACT 1", AssignmentKind.Activity)]
    [InlineData("ACT Pert 1", AssignmentKind.Activity)]
    [InlineData("Keaktifan Pertemuan 1", AssignmentKind.Activity)]
    [InlineData("Laporan Akhir 1", AssignmentKind.LaporanAkhir)]
    [InlineData("Laporan Akhir Pert 2", AssignmentKind.LaporanAkhir)]
    [InlineData("Laporan Akhir Pertemuan 1 | Algoritma Greedy", AssignmentKind.LaporanAkhir)]
    [InlineData("LA 1", AssignmentKind.LaporanAkhir)]
    [InlineData("LA Pert 1", AssignmentKind.LaporanAkhir)]
    [InlineData("LA Pertemuan 2", AssignmentKind.LaporanAkhir)]
    [InlineData("Soal Ujian", null)]
    [InlineData("UJIAN", null)]
    [InlineData("Ujian Jaringan Komputer", null)]
    public void ModuleClassifier_ClassifiesAllObservedIflabPatterns(string name, AssignmentKind? expected)
    {
        Assert.Equal(expected, ModuleClassifier.Classify(name));
    }

    [Fact]
    public void FinalMeetingDetector_ReturnsLastMeetingBeforeUjianIncludingHiddenSections()
    {
        var sections = new List<CourseSection>
        {
            new(1, 0, "General", true),
            new(2, 1, "Pertemuan 1", true),
            new(3, 2, "Pertemuan 2", true),
            new(4, 3, "Pertemuan 3", true),
            new(5, 4, "Pertemuan 4", false),
            new(6, 5, "UJIAN", false)
        };

        Assert.Equal(4, FinalMeetingDetector.DetectFinalMeeting(sections, null));
        Assert.Equal(8, FinalMeetingDetector.DetectFinalMeeting(sections, 8));
    }

    [Fact]
    public void FinalMeetingDetector_ReturnsNullWhenUjianNotPresent()
    {
        var sections = new List<CourseSection>
        {
            new(1, 0, "General", true),
            new(2, 1, "Pertemuan 1", true),
            new(3, 2, "Pertemuan 2", true)
        };

        Assert.Null(FinalMeetingDetector.DetectFinalMeeting(sections, null));
    }

    [Fact]
    public void CyclicLaShiftRule_MapsActivitySameMeetingAndLaNextWithFinalWrap()
    {
        Assert.Equal(new SheetColumnTarget(1, "K"), CyclicLaShiftRule.GetTargetColumn(AssignmentKind.Activity, 1, 4));
        Assert.Equal(new SheetColumnTarget(2, "LA"), CyclicLaShiftRule.GetTargetColumn(AssignmentKind.LaporanAkhir, 1, 4));
        Assert.Equal(new SheetColumnTarget(4, "LA"), CyclicLaShiftRule.GetTargetColumn(AssignmentKind.LaporanAkhir, 3, 4));
        Assert.Equal(new SheetColumnTarget(1, "LA"), CyclicLaShiftRule.GetTargetColumn(AssignmentKind.LaporanAkhir, 4, 4));
        Assert.Equal(new SheetColumnTarget(5, "LA"), CyclicLaShiftRule.GetTargetColumn(AssignmentKind.LaporanAkhir, 4, null));
    }

    [Fact]
    public void LatePenaltyCalculator_AppliesPenaltyAndPlagiarismOverride()
    {
        var settings = new GradingSettings
        {
            MinScore = 1,
            MaxScore = 10,
            PlagiarismScore = 1,
            LatePenaltyPoints = 2,
            MinScoreAfterPenalty = 1
        };

        Assert.Equal(8, LatePenaltyCalculator.CalculateFinalScore(8, isLate: false, isPlagiarism: false, settings));
        Assert.Equal(6, LatePenaltyCalculator.CalculateFinalScore(8, isLate: true, isPlagiarism: false, settings));
        Assert.Equal(1, LatePenaltyCalculator.CalculateFinalScore(2, isLate: true, isPlagiarism: false, settings));
        Assert.Equal(1, LatePenaltyCalculator.CalculateFinalScore(9, isLate: false, isPlagiarism: true, settings));
        Assert.Equal(1, LatePenaltyCalculator.CalculateFinalScore(9, isLate: true, isPlagiarism: true, settings));
    }

    [Fact]
    public void DualKeyStudentMatcher_BindsByNameWithWarningWhen3IA20NpmShifted()
    {
        var participants = new List<ParticipantInfo>
        {
            new(4226, "3IA20 FARROQ AKMAL FAIROS", "50424436@ti.lab.gunadarma.ac.id", "50424436", true, false),
            new(4700, "3IA20 WILLYAM RICHARD WIJAYA", "51424501@ti.lab.gunadarma.ac.id", "51424501", true, true)
        };

        var shiftedRow = new StudentSheetRow(
            RowNumber: 37,
            No: 35,
            AssistantName: "GEDE OKE",
            StudentName: "WILLYAM RICHARD WIJAYA",
            Kelas: "3IA20",
            Npm: "50424436",
            GradeCells: new Dictionary<string, string>());

        var result = DualKeyStudentMatcher.Match(shiftedRow, participants);

        Assert.Equal(MatchStatus.NpmMismatchWarning, result.Status);
        Assert.NotNull(result.Participant);
        Assert.Equal(4700, result.Participant!.UserId);
        Assert.Equal("50424436", result.SheetNpm);
        Assert.Equal("51424501", result.MoodleNpm);
    }

    [Fact]
    public void SmartCourseMatcher_MatchesByClassAndSubjectTokens()
    {
        var courses = new List<CourseInfo>
        {
            new(830, "Sistem Basis Data 1 | 3IA20 | PTA 26/27", "SBD 1 | 3IA20 | PTA 26/27", "Sistem Basis Data 1"),
            new(835, "Jaringan Komputer | 3IA20 | PTA 26/27", "JK | 3IA20 | PTA 26/27", "Jaringan Komputer")
        };

        var matched = SmartCourseMatcher.MatchCourse("Nilai SBD 1 3IA20", "3IA20", "3IA20", courses, null);
        Assert.NotNull(matched);
        Assert.Equal(830, matched!.Id);
    }
}
