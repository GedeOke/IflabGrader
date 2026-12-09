using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Dom;
using IflabGrader.Core.Domain;

namespace IflabGrader.Infrastructure.Moodle;

public static partial class MoodleHtmlParser
{
    [GeneratedRegex(@"name=""logintoken""\s+value=""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LoginTokenRegex();

    [GeneratedRegex(@"""sesskey""\s*:\s*""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SesskeyRegex();

    [GeneratedRegex(@"data-assignmentid=""(\d+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AssignIdRegex();

    [GeneratedRegex(@"data-contextid=""(\d+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ContextIdRegex();

    [GeneratedRegex(@"Grade out of\s*([\d.,]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MaxGradeRegex();

    [GeneratedRegex(@"user/view\.php\?id=(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UserIdFromLinkRegex();

    [GeneratedRegex(@"userid=(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UserIdParamRegex();

    public static string? ExtractLoginToken(string html)
    {
        var m = LoginTokenRegex().Match(html);
        return m.Success ? m.Groups[1].Value : null;
    }

    public static string? ExtractSesskey(string html)
    {
        var m = SesskeyRegex().Match(html);
        return m.Success ? m.Groups[1].Value : null;
    }

    public static (int AssignId, int ContextId) ExtractGraderIds(string graderHtml)
    {
        var a = AssignIdRegex().Match(graderHtml);
        var c = ContextIdRegex().Match(graderHtml);
        if (!a.Success || !c.Success)
        {
            throw new InvalidOperationException("Failed to extract data-assignmentid or data-contextid from Moodle grader page.");
        }

        return (int.Parse(a.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(c.Groups[1].Value, CultureInfo.InvariantCulture));
    }

    public static async Task<AssignmentMetadata> ParseAssignmentViewAsync(
        int cmId,
        int assignId,
        int contextId,
        string viewHtml,
        string baseUrl,
        CancellationToken ct = default)
    {
        var context = BrowsingContext.New(Configuration.Default);
        var doc = await context.OpenAsync(req => req.Content(viewHtml), ct);

        var title = doc.QuerySelector("h1, .page-header-headings h1, title")?.TextContent.Trim() ?? $"Assignment {cmId}";
        var introNode = doc.QuerySelector(".activity-description, #intro, .box.generalbox");
        var introText = introNode is null
            ? string.Empty
            : Regex.Replace(introNode.TextContent.Trim(), @"\n{3,}", "\n\n");

        var attachmentLinks = doc.QuerySelectorAll("a[href*='mod_assign/introattachment']")
            .Select(a => a.GetAttribute("href"))
            .Where(h => !string.IsNullOrWhiteSpace(h));

        var embeddedImages = introNode is null
            ? Enumerable.Empty<string?>()
            : introNode.QuerySelectorAll("img[src]")
                .Select(img => img.GetAttribute("src"))
                .Where(s => !string.IsNullOrWhiteSpace(s)
                            && !s!.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase));

        var attachments = attachmentLinks
            .Concat(embeddedImages)
            .Select(h => ToAbsoluteUrl(baseUrl, h!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        DateTimeOffset? dueDate = null;
        var dueRow = doc.QuerySelectorAll(".activity-dates div, tr")
            .FirstOrDefault(el => el.TextContent.Contains("Due:", StringComparison.OrdinalIgnoreCase));
        if (dueRow is not null)
        {
            var rawDue = dueRow.TextContent.Replace("Due:", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
            if (DateTimeOffset.TryParse(rawDue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
            {
                dueDate = parsed;
            }
        }

        return new AssignmentMetadata(cmId, assignId, contextId, title, introText, attachments, dueDate);
    }

    public static async Task<IReadOnlyDictionary<int, GradingTableRow>> ParseGradingTableAsync(
        string gradingTableHtml,
        string baseUrl,
        CancellationToken ct = default)
    {
        var context = BrowsingContext.New(Configuration.Default);
        var doc = await context.OpenAsync(req => req.Content(gradingTableHtml), ct);
        var result = new Dictionary<int, GradingTableRow>();

        foreach (var tr in doc.QuerySelectorAll("table.generaltable tbody tr, table#submissions tbody tr"))
        {
            var rowIdAttr = tr.GetAttribute("id") ?? string.Empty;
            int? userId = null;

            var checkbox = tr.QuerySelector("input[name='selectedusers']");
            if (checkbox is not null && int.TryParse(checkbox.GetAttribute("value"), out var cbUid))
            {
                userId = cbUid;
            }
            else
            {
                var linkHref = tr.QuerySelector("a[href*='user/view.php'], a[href*='action=grader']")?.GetAttribute("href") ?? string.Empty;
                var m1 = UserIdFromLinkRegex().Match(linkHref);
                var m2 = UserIdParamRegex().Match(linkHref);
                if (m1.Success) userId = int.Parse(m1.Groups[1].Value, CultureInfo.InvariantCulture);
                else if (m2.Success) userId = int.Parse(m2.Groups[1].Value, CultureInfo.InvariantCulture);
            }

            if (!userId.HasValue)
            {
                continue;
            }

            var statusCell = tr.QuerySelector("td.c4, td.submissionstatus, td:has(.submissionstatussubmitted), td:has(.latesubmission)");
            var lateNode = tr.QuerySelector(".latesubmission, .overduesubmission");
            var isLate = lateNode is not null || (statusCell?.TextContent.Contains("late", StringComparison.OrdinalIgnoreCase) ?? false);
            var lateText = lateNode?.TextContent.Trim();

            var quickGradeInput = tr.QuerySelector("input[name^='quickgrade_']");
            var gradeCellText = tr.QuerySelector("td.c5, td.grade")?.TextContent.Trim();
            string? existingGrade = quickGradeInput?.GetAttribute("value")?.Trim();
            if (string.IsNullOrWhiteSpace(existingGrade) && !string.IsNullOrWhiteSpace(gradeCellText))
            {
                var gradeMatch = Regex.Match(gradeCellText, @"([\d.,]+)\s*/\s*[\d.,]+");
                if (gradeMatch.Success)
                {
                    existingGrade = gradeMatch.Groups[1].Value;
                }
            }

            var hasMoodleGrade = !string.IsNullOrWhiteSpace(existingGrade)
                && !string.Equals(existingGrade, "-", StringComparison.Ordinal);

            var files = tr.QuerySelectorAll("a[href*='assignsubmission_file/submission_files']")
                .Select(a =>
                {
                    var href = a.GetAttribute("href") ?? string.Empty;
                    var cleanHref = ToAbsoluteUrl(baseUrl, href);
                    var fileName = WebUtility.UrlDecode(a.TextContent.Trim());
                    if (string.IsNullOrWhiteSpace(fileName))
                    {
                        fileName = Path.GetFileName(new Uri(cleanHref).AbsolutePath);
                    }
                    return new SubmissionFileLink(fileName, cleanHref);
                })
                .DistinctBy(f => f.DownloadUrl, StringComparer.OrdinalIgnoreCase)
                .ToList();

            result[userId.Value] = new GradingTableRow(
                userId.Value,
                existingGrade,
                hasMoodleGrade,
                isLate,
                lateText,
                files);
        }

        return result;
    }

    public static async Task<GradingPanelForm> ParseGradingPanelFormAsync(
        int contextId,
        int userId,
        string fragmentHtml,
        CancellationToken ct = default)
    {
        var context = BrowsingContext.New(Configuration.Default);
        var doc = await context.OpenAsync(req => req.Content(fragmentHtml), ct);

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var el in doc.QuerySelectorAll("input[name], select[name], textarea[name]"))
        {
            var name = el.GetAttribute("name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            if (el.TagName.Equals("INPUT", StringComparison.OrdinalIgnoreCase))
            {
                var type = (el.GetAttribute("type") ?? "text").ToLowerInvariant();
                if (type is "submit" or "button" or "reset" or "image")
                {
                    continue;
                }

                if (type is "checkbox" or "radio" && !el.HasAttribute("checked"))
                {
                    continue;
                }

                fields[name] = el.GetAttribute("value") ?? string.Empty;
            }
            else if (el.TagName.Equals("TEXTAREA", StringComparison.OrdinalIgnoreCase))
            {
                fields[name] = el.TextContent ?? string.Empty;
            }
            else if (el.TagName.Equals("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                var selected = el.QuerySelector("option[selected]") ?? el.QuerySelector("option");
                fields[name] = selected?.GetAttribute("value") ?? string.Empty;
            }
        }

        decimal? maxGrade = null;
        var maxMatch = MaxGradeRegex().Match(fragmentHtml);
        if (maxMatch.Success && decimal.TryParse(maxMatch.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture, out var parsedMax))
        {
            maxGrade = parsedMax;
        }

        var hasRubric = fragmentHtml.Contains("advancedgrading", StringComparison.OrdinalIgnoreCase);
        return new GradingPanelForm(contextId, userId, maxGrade, hasRubric, fields);
    }

    private static string ToAbsoluteUrl(string baseUrl, string href)
    {
        if (Uri.TryCreate(href, UriKind.Absolute, out var abs))
        {
            return abs.ToString();
        }

        return new Uri(new Uri(baseUrl.TrimEnd('/') + "/"), href.TrimStart('/')).ToString();
    }
}
