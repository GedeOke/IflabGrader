using Google.Apis.Sheets.v4;
using Google.Apis.Sheets.v4.Data;
using IflabGrader.Core.Domain;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Infrastructure.Sheets;

public sealed class GoogleSheetsClient
{
    private readonly GoogleAuthProvider _auth;
    private readonly ILogger<GoogleSheetsClient> _logger;

    public GoogleSheetsClient(GoogleAuthProvider auth, ILogger<GoogleSheetsClient> logger)
    {
        _auth = auth;
        _logger = logger;
    }

    public async Task<(string TabName, IReadOnlyList<IReadOnlyList<string>> Grid)> ReadGridAsync(
        string fileId,
        int? gid,
        string? tabNameOverride,
        CancellationToken ct = default)
    {
        using var sheets = await _auth.CreateSheetsServiceAsync(ct);
        var metaReq = sheets.Spreadsheets.Get(fileId);
        metaReq.Fields = "properties.title,sheets.properties(sheetId,title)";
        var meta = await metaReq.ExecuteAsync(ct);

        var targetSheet = ResolveSheetTab(meta.Sheets, gid, tabNameOverride);
        var tabTitle = targetSheet.Properties.Title;

        var range = $"'{tabTitle.Replace("'", "''")}'!A1:AZ200";
        var valuesResp = await sheets.Spreadsheets.Values.Get(fileId, range).ExecuteAsync(ct);

        var grid = new List<IReadOnlyList<string>>();
        if (valuesResp.Values is not null)
        {
            foreach (var row in valuesResp.Values)
            {
                grid.Add(row.Select(v => v?.ToString() ?? string.Empty).ToList());
            }
        }

        _logger.LogInformation("Read native Google Sheet {FileId} tab '{TabTitle}' ({RowCount} rows).", fileId, tabTitle, grid.Count);
        return (tabTitle, grid);
    }

    public async Task UpdateCellsAsync(
        string fileId,
        string tabName,
        IReadOnlyList<GradeCellUpdate> updates,
        CancellationToken ct = default)
    {
        if (updates.Count == 0)
        {
            return;
        }

        using var sheets = await _auth.CreateSheetsServiceAsync(ct);
        var escapedTab = tabName.Replace("'", "''");

        var data = updates.Select(u => new ValueRange
        {
            Range = $"'{escapedTab}'!{u.ColumnA1}{u.RowNumber}",
            Values = [new List<object> { u.Value }]
        }).ToList();

        var batchReq = new BatchUpdateValuesRequest
        {
            ValueInputOption = "USER_ENTERED",
            Data = data
        };

        await sheets.Spreadsheets.Values.BatchUpdate(batchReq, fileId).ExecuteAsync(ct);

        var notedUpdates = updates.Where(u => !string.IsNullOrWhiteSpace(u.Note)).ToList();
        if (notedUpdates.Count > 0)
        {
            var metaReq = sheets.Spreadsheets.Get(fileId);
            metaReq.Fields = "sheets.properties(sheetId,title)";
            var meta = await metaReq.ExecuteAsync(ct);
            var targetSheet = ResolveSheetTab(meta.Sheets, gid: null, tabNameOverride: tabName);
            var sheetId = targetSheet.Properties.SheetId
                ?? throw new InvalidOperationException($"Worksheet '{tabName}' is missing SheetId.");

            var noteRequests = notedUpdates.Select(u => new Request
            {
                UpdateCells = new UpdateCellsRequest
                {
                    Start = new GridCoordinate
                    {
                        SheetId = sheetId,
                        RowIndex = u.RowNumber - 1,
                        ColumnIndex = u.ColumnIndex
                    },
                    Rows =
                    [
                        new RowData
                        {
                            Values = [new CellData { Note = u.Note }]
                        }
                    ],
                    Fields = "note"
                }
            }).ToList();

            await sheets.Spreadsheets.BatchUpdate(
                new BatchUpdateSpreadsheetRequest { Requests = noteRequests },
                fileId).ExecuteAsync(ct);
        }

        _logger.LogInformation("Updated {Count} cells ({NoteCount} with notes) in native Google Sheet {FileId} tab '{TabName}'.",
            updates.Count, notedUpdates.Count, fileId, tabName);
    }

    private static Sheet ResolveSheetTab(IList<Sheet> sheets, int? gid, string? tabNameOverride)
    {
        if (!string.IsNullOrWhiteSpace(tabNameOverride))
        {
            var byName = sheets.FirstOrDefault(s =>
                string.Equals(s.Properties.Title, tabNameOverride, StringComparison.OrdinalIgnoreCase));
            if (byName is not null) return byName;
        }

        if (gid.HasValue)
        {
            var byGid = sheets.FirstOrDefault(s => s.Properties.SheetId == gid.Value);
            if (byGid is not null) return byGid;
        }

        return sheets.FirstOrDefault()
            ?? throw new InvalidOperationException("Spreadsheet contains no worksheet tabs.");
    }
}
