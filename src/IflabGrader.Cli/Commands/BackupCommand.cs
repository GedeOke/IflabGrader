using System.CommandLine;
using System.Text.RegularExpressions;
using IflabGrader.Application.Services;
using IflabGrader.Core.Config;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;

namespace IflabGrader.Cli.Commands;

public static partial class BackupCommand
{
    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonAlnumRegex();

    public static Command Build(IServiceProvider services)
    {
        var urlOpt = new Option<string?>("--url") { Description = "URL Google Spreadsheet kelas yang ingin di-backup." };
        var assistantOpt = new Option<string?>("--assistant") { Description = "Nama asisten yang belum menilai (persis seperti di kolom ASISTEN spreadsheet)." };
        var kelasOpt = new Option<string?>("--kelas") { Description = "Kode kelas (opsional, misal 3IA20)." };
        var courseNameOpt = new Option<string?>("--course-name") { Description = "Nama course di IFLab (opsional, misal 'SBD 1 | 3IA20')." };
        var courseIdOpt = new Option<int?>("--course") { Description = "Course ID numerik Moodle (opsional)." };
        var meetingsOpt = new Option<string?>("--meetings") { Description = "Daftar pertemuan yang ingin di-backup (misal '2', '1,2,3', atau '1-3'; kosongkan untuk semua)." };
        var allowMismatchOpt = new Option<bool>("--allow-npm-mismatch") { Description = "Izinkan baris dengan warning mismatch NPM." };

        var cmd = new Command("backup", "Menu terpisah untuk membantu menilai tugas asisten lain tanpa mengubah appsettings.json.");
        cmd.Options.Add(urlOpt);
        cmd.Options.Add(assistantOpt);
        cmd.Options.Add(kelasOpt);
        cmd.Options.Add(courseNameOpt);
        cmd.Options.Add(courseIdOpt);
        cmd.Options.Add(meetingsOpt);
        cmd.Options.Add(allowMismatchOpt);

        cmd.SetAction(async (parseResult, ct) =>
            await ExecuteAsync(
                services,
                parseResult.GetValue(urlOpt),
                parseResult.GetValue(assistantOpt),
                parseResult.GetValue(kelasOpt),
                parseResult.GetValue(courseNameOpt),
                parseResult.GetValue(courseIdOpt),
                parseResult.GetValue(meetingsOpt),
                parseResult.GetValue(allowMismatchOpt),
                interactive: false,
                ct));

        return cmd;
    }

    public static async Task<int> RunInteractiveAsync(IServiceProvider services, CancellationToken ct, bool showLogo = true)
    {
        var settings = services.GetRequiredService<AppSettings>();
        ConsoleUi.RenderHeader("backup", settings.Assistant.Name, "Mode Backup Asisten (terpisah dari pipeline utama)", showLogo: showLogo);

        string url;
        string? defaultKelas = null;
        string? defaultCourseName = null;
        int? defaultCourseId = null;

        if (settings.Spreadsheets.Count > 0)
        {
            const string pasteNew = "Paste link spreadsheet baru dari AT";
            var choices = settings.Spreadsheets
                .Select((s, idx) =>
                {
                    var label = !string.IsNullOrWhiteSpace(s.CourseName)
                        ? $"{idx + 1}. {s.CourseName}"
                        : !string.IsNullOrWhiteSpace(s.Kelas)
                            ? $"{idx + 1}. {s.Kelas}"
                            : $"{idx + 1}. {s.Url}";
                    return (Label: Markup.Escape(label), Entry: s);
                })
                .ToList();

            var selected = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("Pilih spreadsheet target backup:")
                    .HighlightStyle(ConsoleUi.HighlightStyle)
                    .AddChoices(choices.Select(c => c.Label).Append(pasteNew)));

            if (selected == pasteNew)
            {
                url = AnsiConsole.Prompt(new TextPrompt<string>("Paste URL Google Spreadsheet:").Validate(v =>
                    !string.IsNullOrWhiteSpace(v) && v.Contains("docs.google.com", StringComparison.OrdinalIgnoreCase)
                        ? ValidationResult.Success()
                        : ValidationResult.Error("Masukkan URL Google Spreadsheet yang valid.")));
            }
            else
            {
                var picked = choices.First(c => c.Label == selected).Entry;
                url = picked.Url;
                defaultKelas = picked.Kelas;
                defaultCourseName = picked.CourseName;
                defaultCourseId = picked.CourseIdOverride;
            }
        }
        else
        {
            url = AnsiConsole.Prompt(new TextPrompt<string>("Paste URL Google Spreadsheet:").Validate(v =>
                !string.IsNullOrWhiteSpace(v) ? ValidationResult.Success() : ValidationResult.Error("URL wajib diisi.")));
        }

        var assistantName = AnsiConsole.Prompt(
            new TextPrompt<string>("Nama asisten yang di-backup (persis seperti di kolom ASISTEN):")
                .Validate(v => !string.IsNullOrWhiteSpace(v)
                    ? ValidationResult.Success()
                    : ValidationResult.Error("Nama asisten wajib diisi.")))
            .Trim();

        var kelasPrompt = new TextPrompt<string>("Kode kelas (misal 3IA20, kosongkan untuk auto-detect):").AllowEmpty();
        if (!string.IsNullOrWhiteSpace(defaultKelas)) kelasPrompt.DefaultValue(defaultKelas);
        var kelas = AnsiConsole.Prompt(kelasPrompt).Trim();

        var coursePrompt = new TextPrompt<string>("Nama course IFLab (misal 'SBD 1 | 3IA20', kosongkan untuk auto-detect):").AllowEmpty();
        if (!string.IsNullOrWhiteSpace(defaultCourseName)) coursePrompt.DefaultValue(defaultCourseName);
        var courseName = AnsiConsole.Prompt(coursePrompt).Trim();

        var meetingsRaw = AnsiConsole.Prompt(
            new TextPrompt<string>("Pertemuan ke- berapa saja? (misal '2', '1,2,3', '1-3', atau kosongkan untuk semua):")
                .AllowEmpty()).Trim();

        var allowMismatch = AnsiConsole.Confirm("Izinkan baris dengan warning NPM mismatch?", defaultValue: false);

        return await ExecuteAsync(
            services,
            url,
            assistantName,
            string.IsNullOrWhiteSpace(kelas) ? null : kelas,
            string.IsNullOrWhiteSpace(courseName) ? null : courseName,
            defaultCourseId,
            string.IsNullOrWhiteSpace(meetingsRaw) ? null : meetingsRaw,
            allowMismatch,
            interactive: true,
            ct);
    }

    public static async Task<int> ExecuteAsync(
        IServiceProvider services,
        string? url,
        string? assistantName,
        string? kelas,
        string? courseName,
        int? courseIdOverride,
        string? meetingsRaw,
        bool allowMismatch,
        bool interactive,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(assistantName))
        {
            if (!interactive)
            {
                return await RunInteractiveAsync(services, ct);
            }

            ConsoleUi.RenderErrorState("Input Tidak Lengkap", "URL spreadsheet dan nama asisten wajib diisi.", "Jalankan ulang menu Backup Asisten.");
            return 1;
        }

        var meetingSet = ParseMeetingList(meetingsRaw);
        var spreadsheet = new SpreadsheetEntry
        {
            Url = url.Trim(),
            Kelas = string.IsNullOrWhiteSpace(kelas) ? null : kelas.Trim(),
            CourseName = string.IsNullOrWhiteSpace(courseName) ? null : courseName.Trim(),
            CourseIdOverride = courseIdOverride
        };

        var scopeOverride = new ScanScopeOverride(
            Spreadsheet: spreadsheet,
            AssistantName: assistantName.Trim(),
            MeetingNumbers: meetingSet.Count > 0 ? meetingSet : null,
            BatchIdPrefix: BuildBackupPrefix(assistantName));

        return await AutoCommand.ExecuteAsync(
            services,
            courseId: courseIdOverride,
            meeting: null,
            allowMismatch: allowMismatch,
            ct: ct,
            scopeOverride: scopeOverride,
            headerCommandName: "backup",
            showLogo: !interactive);
    }

    public static HashSet<int> ParseMeetingList(string? raw)
    {
        var result = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        foreach (var part in raw.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var token = part.Trim();
            var dashIdx = token.IndexOf('-');
            if (dashIdx > 0 && dashIdx < token.Length - 1
                && int.TryParse(token[..dashIdx], out var start)
                && int.TryParse(token[(dashIdx + 1)..], out var end)
                && start > 0 && end >= start && end <= 30)
            {
                for (var m = start; m <= end; m++)
                {
                    result.Add(m);
                }
            }
            else if (int.TryParse(token, out var single) && single > 0)
            {
                result.Add(single);
            }
        }

        return result;
    }

    public static string BuildBackupPrefix(string assistantName)
    {
        var slug = NonAlnumRegex().Replace(assistantName.Trim().ToLowerInvariant(), "_").Trim('_');
        if (string.IsNullOrWhiteSpace(slug))
        {
            slug = "asisten";
        }

        if (slug.Length > 20)
        {
            slug = slug[..20].TrimEnd('_');
        }

        return $"backup_{slug}_";
    }
}
