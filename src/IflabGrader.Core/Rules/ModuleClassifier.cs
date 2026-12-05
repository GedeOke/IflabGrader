using System.Text.RegularExpressions;
using IflabGrader.Core.Domain;

namespace IflabGrader.Core.Rules;

public static partial class ModuleClassifier
{
    [GeneratedRegex(@"\bujian\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UjianRegex();

    [GeneratedRegex(@"\b(laporan\s*akhir|la)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LaporanAkhirRegex();

    [GeneratedRegex(@"\b(activity|act|keaktifan)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ActivityRegex();

    public static AssignmentKind? Classify(string moduleName)
    {
        if (string.IsNullOrWhiteSpace(moduleName) || UjianRegex().IsMatch(moduleName))
        {
            return null;
        }

        if (LaporanAkhirRegex().IsMatch(moduleName))
        {
            return AssignmentKind.LaporanAkhir;
        }

        if (ActivityRegex().IsMatch(moduleName))
        {
            return AssignmentKind.Activity;
        }

        return null;
    }

    public static bool IsUjianSection(string sectionTitle) =>
        !string.IsNullOrWhiteSpace(sectionTitle) && UjianRegex().IsMatch(sectionTitle);
}
