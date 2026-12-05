using IflabGrader.Core.Config;

namespace IflabGrader.Core.Rules;

public static class LatePenaltyCalculator
{
    public static int CalculateFinalScore(
        int rawScore,
        bool isLate,
        bool isPlagiarism,
        GradingSettings settings)
    {
        if (isPlagiarism)
        {
            return settings.PlagiarismScore;
        }

        var clamped = Math.Clamp(rawScore, settings.MinScore, settings.MaxScore);
        if (!isLate)
        {
            return clamped;
        }

        return Math.Max(settings.MinScoreAfterPenalty, clamped - settings.LatePenaltyPoints);
    }
}
