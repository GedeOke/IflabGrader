using System.Globalization;
using System.Text.RegularExpressions;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Rules;

namespace IflabGrader.Infrastructure.Sheets;

public static partial class SheetLayoutParser
{
    [GeneratedRegex(@"/spreadsheets/d/([a-zA-Z0-9_-]+)", RegexOptions.CultureInvariant)]
    private static partial Regex FileIdRegex();

    [GeneratedRegex(@"[?&#]gid=(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex GidRegex();

    [GeneratedRegex(@"PERTEMUAN\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MeetingHeaderRegex();

    public static (string FileId, int? Gid) ParseSpreadsheetUrl(string url)
    {
        var fileMatch = FileIdRegex().Match(url);
        if (!fileMatch.Success)
        {
            throw new ArgumentException($"Invalid Google Sheets URL: '{url}'", nameof(url));
        }

        int? gid = null;
        var gidMatch = GidRegex().Match(url);
        if (gidMatch.Success && int.TryParse(gidMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var parsedGid))
        {
            gid = parsedGid;
        }

        return (fileMatch.Groups[1].Value, gid);
    }

    public static string ColumnIndexToLetter(int zeroBasedIndex)
    {
        var dividend = zeroBasedIndex + 1;
        var name = string.Empty;
        while (dividend > 0)
        {
            var modulo = (dividend - 1) % 26;
            name = Convert.ToChar('A' + modulo) + name;
            dividend = (dividend - modulo) / 26;
        }

        return name;
    }

    public static ParsedSheet Parse(
        string fileId,
        string fileTitle,
        string tabName,
        string mimeType,
        IReadOnlyList<IReadOnlyList<string>> grid,
        string assistantName)
    {
        if (grid.Count < 3)
        {
            throw new InvalidOperationException($"Sheet '{fileTitle}/{tabName}' has fewer than 3 rows.");
        }

        var row1 = grid[0];
        var row2 = grid[1];
        var colCount = Math.Max(row1.Count, row2.Count);

        var colNo = FindColumnIndex(row1, "NO", 0);
        var colAsisten = FindColumnIndex(row1, "ASISTEN", 1);
        var colNama = FindColumnIndex(row1, "NAMA", 2);
        var colKelas = FindColumnIndex(row1, "KELAS", 3);
        var colNpm = FindColumnIndex(row1, "NPM", 4);

        var columnIndexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var currentMeeting = 0;
        var maxMeeting = 0;

        for (var c = 0; c < colCount; c++)
        {
            var top = GetCell(row1, c);
            var sub = GetCell(row2, c);

            var m = MeetingHeaderRegex().Match(top);
            if (m.Success)
            {
                currentMeeting = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (currentMeeting > maxMeeting) maxMeeting = currentMeeting;
            }
            else if (top.Contains("UJIAN", StringComparison.OrdinalIgnoreCase))
            {
                currentMeeting = 0;
            }

            if (currentMeeting > 0 && !string.IsNullOrWhiteSpace(sub))
            {
                var key = CyclicLaShiftRule.BuildCellKey(currentMeeting, sub);
                columnIndexes[key] = c;
            }
        }

        var targetAssistant = assistantName.Trim();
        var currentAssistant = string.Empty;
        var currentKelas = string.Empty;
        var detectedKelas = string.Empty;
        var expectedNo = 1;
        var students = new List<StudentSheetRow>();

        for (var r = 2; r < grid.Count; r++)
        {
            var row = grid[r];
            var rawNo = GetCell(row, colNo);
            var rawAsisten = GetCell(row, colAsisten);
            var rawNama = GetCell(row, colNama);
            var rawKelas = GetCell(row, colKelas);
            var rawNpm = GetCell(row, colNpm);

            if (!int.TryParse(rawNo, CultureInfo.InvariantCulture, out var parsedNo))
            {
                if (students.Count > 0 || expectedNo > 1)
                {
                    break;
                }
                continue;
            }

            // Stop when trailing secondary tables start (No resets or jumps unexpectedly)
            if (parsedNo != expectedNo)
            {
                if (expectedNo > 1)
                {
                    break;
                }
            }

            expectedNo = parsedNo + 1;

            if (!string.IsNullOrWhiteSpace(rawAsisten))
            {
                currentAssistant = rawAsisten.Trim();
            }

            if (!string.IsNullOrWhiteSpace(rawKelas))
            {
                currentKelas = rawKelas.Trim();
                if (string.IsNullOrWhiteSpace(detectedKelas))
                {
                    detectedKelas = currentKelas;
                }
            }

            if (string.IsNullOrWhiteSpace(rawNama) && string.IsNullOrWhiteSpace(rawNpm))
            {
                continue;
            }

            if (!string.Equals(currentAssistant, targetAssistant, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var grades = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in columnIndexes)
            {
                grades[kv.Key] = GetCell(row, kv.Value);
            }

            students.Add(new StudentSheetRow(
                RowNumber: r + 1,
                No: parsedNo,
                AssistantName: currentAssistant,
                StudentName: rawNama.Trim(),
                Kelas: currentKelas,
                Npm: rawNpm.Trim(),
                GradeCells: grades));
        }

        return new ParsedSheet(
            FileId: fileId,
            FileTitle: fileTitle,
            TabName: tabName,
            MimeType: mimeType,
            Kelas: detectedKelas,
            MaxMeetingColumns: maxMeeting,
            ColumnIndexes: columnIndexes,
            AssistantStudents: students);
    }

    private static int FindColumnIndex(IReadOnlyList<string> header, string label, int fallback)
    {
        for (var i = 0; i < header.Count; i++)
        {
            if (string.Equals(header[i].Trim(), label, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return fallback;
    }

    private static string GetCell(IReadOnlyList<string> row, int index) =>
        index >= 0 && index < row.Count ? row[index].Trim() : string.Empty;
}
