using System.Text;
using UglyToad.PdfPig;

namespace IflabGrader.Infrastructure.Workspace;

public static class PdfTextExtractor
{
    public const int MinimumMeaningfulCharacters = 30;

    public static string? TryExtractText(byte[] pdfBytes)
    {
        if (pdfBytes is null || pdfBytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var document = PdfDocument.Open(pdfBytes);
            var sb = new StringBuilder();

            for (var i = 1; i <= document.NumberOfPages; i++)
            {
                var page = document.GetPage(i);
                var pageText = page.Text?.Trim();
                if (string.IsNullOrWhiteSpace(pageText))
                {
                    continue;
                }

                if (sb.Length > 0)
                {
                    sb.AppendLine();
                }

                sb.AppendLine($"--- Page {i} ---");
                sb.AppendLine(pageText);
            }

            var result = sb.ToString().Trim();
            var nonWhitespaceCount = result.Count(c => !char.IsWhiteSpace(c));
            return nonWhitespaceCount >= MinimumMeaningfulCharacters ? result : null;
        }
        catch
        {
            return null;
        }
    }
}
