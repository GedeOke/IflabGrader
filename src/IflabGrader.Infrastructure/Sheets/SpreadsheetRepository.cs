using IflabGrader.Core.Config;
using IflabGrader.Core.Domain;
using IflabGrader.Core.Repositories;
using Microsoft.Extensions.Logging;

namespace IflabGrader.Infrastructure.Sheets;

public sealed class SpreadsheetRepository : ISpreadsheetRepository
{
    public const string NativeGoogleSheetMimeType = "application/vnd.google-apps.spreadsheet";

    private readonly GoogleAuthProvider _auth;
    private readonly GoogleSheetsClient _sheetsClient;
    private readonly GoogleDriveXlsxClient _xlsxClient;
    private readonly ILogger<SpreadsheetRepository> _logger;

    public SpreadsheetRepository(
        GoogleAuthProvider auth,
        GoogleSheetsClient sheetsClient,
        GoogleDriveXlsxClient xlsxClient,
        ILogger<SpreadsheetRepository> logger)
    {
        _auth = auth;
        _sheetsClient = sheetsClient;
        _xlsxClient = xlsxClient;
        _logger = logger;
    }

    public async Task<ParsedSheet> ReadSheetAsync(
        SpreadsheetEntry entry,
        string assistantName,
        CancellationToken ct = default)
    {
        var (fileId, gid) = SheetLayoutParser.ParseSpreadsheetUrl(entry.Url);

        using var drive = await _auth.CreateDriveServiceAsync(ct);
        var fileReq = drive.Files.Get(fileId);
        fileReq.Fields = "id,name,mimeType";
        var fileMeta = await fileReq.ExecuteAsync(ct);

        var fileTitle = fileMeta.Name ?? fileId;
        var mimeType = fileMeta.MimeType ?? NativeGoogleSheetMimeType;

        _logger.LogInformation("Detected spreadsheet '{Title}' ({FileId}) mimeType={MimeType}.", fileTitle, fileId, mimeType);

        var (tabName, grid) = string.Equals(mimeType, NativeGoogleSheetMimeType, StringComparison.OrdinalIgnoreCase)
            ? await _sheetsClient.ReadGridAsync(fileId, gid, entry.TabName, ct)
            : await _xlsxClient.ReadGridAsync(fileId, entry.TabName, ct);

        return SheetLayoutParser.Parse(fileId, fileTitle, tabName, mimeType, grid, assistantName);
    }

    public async Task UpdateGradeCellsAsync(
        SpreadsheetEntry entry,
        ParsedSheet sheet,
        IReadOnlyList<GradeCellUpdate> updates,
        CancellationToken ct = default)
    {
        if (updates.Count == 0)
        {
            return;
        }

        if (string.Equals(sheet.MimeType, NativeGoogleSheetMimeType, StringComparison.OrdinalIgnoreCase))
        {
            await _sheetsClient.UpdateCellsAsync(sheet.FileId, sheet.TabName, updates, ct);
        }
        else
        {
            await _xlsxClient.UpdateCellsAsync(sheet.FileId, sheet.TabName, updates, ct);
        }
    }
}
