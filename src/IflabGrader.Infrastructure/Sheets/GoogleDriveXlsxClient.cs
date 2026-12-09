using ClosedXML.Excel;
using Google.Apis.Download;
using Google.Apis.Upload;
using IflabGrader.Core.Domain;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Infrastructure.Sheets;

public sealed class GoogleDriveXlsxClient
{
    private const string XlsxMimeType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private readonly GoogleAuthProvider _auth;
    private readonly ILogger<GoogleDriveXlsxClient> _logger;

    public GoogleDriveXlsxClient(GoogleAuthProvider auth, ILogger<GoogleDriveXlsxClient> logger)
    {
        _auth = auth;
        _logger = logger;
    }

    public async Task<(string TabName, IReadOnlyList<IReadOnlyList<string>> Grid)> ReadGridAsync(
        string fileId,
        string? tabNameOverride,
        CancellationToken ct = default)
    {
        using var drive = await _auth.CreateDriveServiceAsync(ct);
        using var ms = new MemoryStream();
        var dl = await drive.Files.Get(fileId).DownloadAsync(ms, ct);
        if (dl.Status != DownloadStatus.Completed || dl.Exception is not null)
        {
            throw new InvalidOperationException($"Failed downloading Drive .xlsx '{fileId}' (status={dl.Status}).", dl.Exception);
        }
        ms.Position = 0;

        var result = ReadWorkbookStream(ms, tabNameOverride);
        _logger.LogInformation("Read Drive .xlsx {FileId} tab '{TabName}' ({RowCount} rows).", fileId, result.TabName, result.Grid.Count);
        return result;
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

        using var drive = await _auth.CreateDriveServiceAsync(ct);
        using var downloadStream = new MemoryStream();
        var dl = await drive.Files.Get(fileId).DownloadAsync(downloadStream, ct);
        if (dl.Status != DownloadStatus.Completed || dl.Exception is not null)
        {
            throw new InvalidOperationException($"Failed downloading Drive .xlsx '{fileId}' before update (status={dl.Status}).", dl.Exception);
        }
        downloadStream.Position = 0;

        using var updatedStream = UpdateWorkbookStream(downloadStream, tabName, updates);
        var metadata = new Google.Apis.Drive.v3.Data.File();
        var uploadReq = drive.Files.Update(metadata, fileId, updatedStream, XlsxMimeType);
        var uploadResult = await uploadReq.UploadAsync(ct);

        if (uploadResult.Status != UploadStatus.Completed || uploadResult.Exception is not null)
        {
            throw new InvalidOperationException($"Failed uploading updated .xlsx '{fileId}' to Google Drive (status={uploadResult.Status}).", uploadResult.Exception);
        }

        _logger.LogInformation("Updated {Count} cells in Drive .xlsx {FileId} tab '{TabName}'.", updates.Count, fileId, tabName);
    }

    public static (string TabName, IReadOnlyList<IReadOnlyList<string>> Grid) ReadWorkbookStream(
        Stream xlsxStream,
        string? tabNameOverride)
    {
        using var wb = new XLWorkbook(xlsxStream);
        var ws = ResolveWorksheet(wb, tabNameOverride);
        var lastRow = Math.Min(ws.LastRowUsed()?.RowNumber() ?? 0, 200);
        var lastCol = Math.Min(ws.LastColumnUsed()?.ColumnNumber() ?? 0, 52);

        var grid = new List<IReadOnlyList<string>>(lastRow);
        for (var r = 1; r <= lastRow; r++)
        {
            var rowValues = new List<string>(lastCol);
            for (var c = 1; c <= lastCol; c++)
            {
                rowValues.Add(ws.Cell(r, c).GetFormattedString());
            }

            grid.Add(rowValues);
        }

        return (ws.Name, grid);
    }

    public static MemoryStream UpdateWorkbookStream(
        Stream xlsxStream,
        string? tabName,
        IReadOnlyList<GradeCellUpdate> updates)
    {
        using var wb = new XLWorkbook(xlsxStream);
        var ws = ResolveWorksheet(wb, tabName);

        foreach (var u in updates)
        {
            var cell = ws.Cell(u.RowNumber, u.ColumnIndex + 1);
            if (int.TryParse(u.Value, out var intVal))
            {
                cell.Value = intVal;
            }
            else
            {
                cell.Value = u.Value;
            }

            if (!string.IsNullOrWhiteSpace(u.Note))
            {
                if (cell.HasComment)
                {
                    cell.Clear(XLClearOptions.Comments);
                }

                cell.CreateComment().AddText(u.Note);
            }
        }

        var output = new MemoryStream();
        wb.SaveAs(output);
        output.Position = 0;
        return output;
    }

    private static IXLWorksheet ResolveWorksheet(XLWorkbook wb, string? tabName)
    {
        if (!string.IsNullOrWhiteSpace(tabName))
        {
            var match = wb.Worksheets.FirstOrDefault(w =>
                string.Equals(w.Name, tabName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return wb.Worksheets.First();
    }
}
