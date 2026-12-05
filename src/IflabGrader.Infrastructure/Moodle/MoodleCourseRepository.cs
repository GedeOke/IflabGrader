using System.Text.Json;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Infrastructure.Moodle;

public sealed class MoodleCourseRepository : IMoodleCourseRepository
{
    private readonly MoodleRpcClient _rpc;
    private readonly ILogger<MoodleCourseRepository> _logger;

    public MoodleCourseRepository(MoodleRpcClient rpc, ILogger<MoodleCourseRepository> logger)
    {
        _rpc = rpc;
        _logger = logger;
    }

    public async Task<IReadOnlyList<CourseInfo>> GetEnrolledCoursesAsync(CancellationToken ct = default)
    {
        var results = new List<CourseInfo>();
        var offset = 0;
        const int limit = 50;

        while (true)
        {
            var data = await _rpc.CallAsync(
                "core_course_get_enrolled_courses_by_timeline_classification",
                new
                {
                    offset,
                    limit,
                    classification = "all",
                    sort = "fullname",
                    customfieldname = string.Empty,
                    customfieldvalue = string.Empty
                },
                ct);

            if (!data.TryGetProperty("courses", out var coursesEl) || coursesEl.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            var count = 0;
            foreach (var c in coursesEl.EnumerateArray())
            {
                count++;
                results.Add(new CourseInfo(
                    Id: c.GetProperty("id").GetInt32(),
                    FullName: c.TryGetProperty("fullname", out var fn) ? fn.GetString() ?? string.Empty : string.Empty,
                    ShortName: c.TryGetProperty("shortname", out var sn) ? sn.GetString() ?? string.Empty : string.Empty,
                    Category: c.TryGetProperty("coursecategory", out var cat) ? cat.GetString() ?? string.Empty : string.Empty));
            }

            if (count < limit)
            {
                break;
            }

            offset = data.TryGetProperty("nextoffset", out var nextEl) ? nextEl.GetInt32() : offset + limit;
        }

        _logger.LogInformation("Loaded {Count} enrolled courses from Moodle.", results.Count);
        return results;
    }

    public async Task<CourseState> GetCourseStateAsync(int courseId, CancellationToken ct = default)
    {
        var data = await _rpc.CallAsync("core_courseformat_get_state", new { courseid = courseId }, ct);
        var stateJson = data.GetString() ?? throw new InvalidOperationException($"Empty course state for course {courseId}.");

        using var doc = JsonDocument.Parse(stateJson);
        var sections = new List<CourseSection>();
        if (doc.RootElement.TryGetProperty("section", out var secEl))
        {
            foreach (var s in secEl.EnumerateArray())
            {
                sections.Add(new CourseSection(
                    Id: ReadInt(s, "id"),
                    Number: ReadInt(s, "number"),
                    Title: s.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty,
                    Visible: !s.TryGetProperty("visible", out var v) || v.GetBoolean()));
            }
        }

        var modules = new List<CourseModule>();
        if (doc.RootElement.TryGetProperty("cm", out var cmEl))
        {
            foreach (var m in cmEl.EnumerateArray())
            {
                modules.Add(new CourseModule(
                    CmId: ReadInt(m, "id"),
                    ModuleType: m.TryGetProperty("module", out var mt) ? mt.GetString() ?? string.Empty : string.Empty,
                    SectionNumber: ReadInt(m, "sectionnumber"),
                    Name: m.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty,
                    Url: m.TryGetProperty("url", out var u) ? u.GetString() ?? string.Empty : string.Empty,
                    Visible: !m.TryGetProperty("visible", out var v) || v.GetBoolean()));
            }
        }

        _logger.LogInformation("Course {CourseId}: {SectionCount} sections, {ModuleCount} modules.", courseId, sections.Count, modules.Count);
        return new CourseState(courseId, sections, modules);
    }

    private static int ReadInt(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var p)) return 0;
        return p.ValueKind == JsonValueKind.Number ? p.GetInt32() : int.Parse(p.GetString() ?? "0");
    }
}
