using ClosedXML.Excel;
using IflabGrader.Core.Domain;
using IflabGrader.Infrastructure.Sheets;

namespace IflabGrader.Tests.Infrastructure;

public sealed class SheetLayoutParserTests
{
    [Fact]
    public void ParseSpreadsheetUrl_ExtractsFileIdAndGidForBothNativeAndDriveXlsx()
    {
        var (id1, gid1) = SheetLayoutParser.ParseSpreadsheetUrl(
            "https://docs.google.com/spreadsheets/d/1lBR2AlbbgCF9Asg4TOsTNz5p-60AdCxde2J-WbqYNFI/edit?gid=2065771122#gid=2065771122");
        Assert.Equal("1lBR2AlbbgCF9Asg4TOsTNz5p-60AdCxde2J-WbqYNFI", id1);
        Assert.Equal(2065771122, gid1);

        var (id2, gid2) = SheetLayoutParser.ParseSpreadsheetUrl(
            "https://docs.google.com/spreadsheets/d/1FGKeHc4i0FlmDsEyoaYPaq337Iz5P_eU/edit?rtpof=true&sd=true&gid=1431504983#gid=1431504983");
        Assert.Equal("1FGKeHc4i0FlmDsEyoaYPaq337Iz5P_eU", id2);
        Assert.Equal(1431504983, gid2);
    }

    [Fact]
    public void Parse_ForwardFillsMergedAssistantStopsAtTrailingTableAndExcludesGedePutu()
    {
        var grid = new List<IReadOnlyList<string>>
        {
            new[] { "No", "ASISTEN", "NAMA", "KELAS", "NPM", "PERTEMUAN 1", "", "", "", "PERTEMUAN 2", "", "", "", "Ujian" },
            new[] { "", "", "", "", "", "TP", "LP", "LA", "K", "TP", "LP", "LA", "K", "" },
            new[] { "1", "GEDE PUTU", "CELVIN SAPUTRA", "3IA17", "50424269", "10", "10", "", "10", "10", "10", "9", "10", "" },
            new[] { "2", "", "DAFFA NAUFAL", "", "50424289", "10", "10", "", "10", "10", "10", "9", "10", "" },
            new[] { "3", "GEDE OKE", "RAHMAT IKHSAN", "", "51424138", "0", "0", "", "", "10", "10", "", "", "" },
            new[] { "4", "", "RAKHA PUTRA", "", "51424159", "10", "10", "", "", "10", "6", "", "", "" },
            new[] { "", "", "", "", "", "", "", "", "", "", "", "", "", "" },
            new[] { "1", "GEDE OKE", "TRAILING SUMMARY ROW", "3IA17", "99999999", "", "", "", "", "", "", "", "", "" }
        };

        var parsed = SheetLayoutParser.Parse("file1", "SBD 1", "3IA17", SpreadsheetRepository.NativeGoogleSheetMimeType, grid, "Gede Oke");

        Assert.Equal("3IA17", parsed.Kelas);
        Assert.Equal(2, parsed.MaxMeetingColumns);
        Assert.Equal(7, parsed.ColumnIndexes["P1_LA"]);
        Assert.Equal(8, parsed.ColumnIndexes["P1_K"]);
        Assert.Equal(11, parsed.ColumnIndexes["P2_LA"]);
        Assert.Equal(12, parsed.ColumnIndexes["P2_K"]);
        Assert.Equal(2, parsed.AssistantStudents.Count);
        Assert.Equal("51424138", parsed.AssistantStudents[0].Npm);
        Assert.Equal("51424159", parsed.AssistantStudents[1].Npm);
        Assert.Equal("3IA17", parsed.AssistantStudents[1].Kelas);
        Assert.Equal(5, parsed.AssistantStudents[0].RowNumber);
    }

    [Fact]
    public void ClosedXmlUpdate_ModifiesOnlyTargetGradeCellLeavingIdentityColumnsUntouched()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("3IA20");
        ws.Cell(1, 1).Value = "No";
        ws.Cell(1, 5).Value = "NPM";
        ws.Cell(1, 9).Value = "K";
        ws.Cell(3, 1).Value = 1;
        ws.Cell(3, 5).Value = "51424475";
        ws.Cell(3, 9).Value = "";

        using var input = new MemoryStream();
        wb.SaveAs(input);
        input.Position = 0;

        using var updated = GoogleDriveXlsxClient.UpdateWorkbookStream(
            input,
            "3IA20",
            [new GradeCellUpdate(RowNumber: 3, ColumnIndex: 8, ColumnA1: "I", Value: "9")]);

        using var verifyWb = new XLWorkbook(updated);
        var verifyWs = verifyWb.Worksheet("3IA20");
        Assert.Equal("51424475", verifyWs.Cell(3, 5).GetString());
        Assert.Equal(9, verifyWs.Cell(3, 9).GetValue<int>());
        Assert.False(verifyWs.Cell(3, 9).HasComment);
    }

    [Fact]
    public void ClosedXmlUpdate_WritesCellCommentForZeroAndOneWithoutTouchingOtherCells()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("3IA20");
        ws.Cell(3, 5).Value = "51424475";
        ws.Cell(3, 9).Value = "";
        ws.Cell(4, 5).Value = "51424476";
        ws.Cell(4, 9).Value = "";

        using var input = new MemoryStream();
        wb.SaveAs(input);
        input.Position = 0;

        using var updated = GoogleDriveXlsxClient.UpdateWorkbookStream(
            input,
            "3IA20",
            [
                new GradeCellUpdate(3, 8, "I", "0", "Tidak mengumpulkan tugas hingga batas waktu."),
                new GradeCellUpdate(4, 8, "I", "1", "Terindikasi plagiat dengan NPM 51424499.")
            ]);

        using var verifyWb = new XLWorkbook(updated);
        var verifyWs = verifyWb.Worksheet("3IA20");
        Assert.Equal("51424475", verifyWs.Cell(3, 5).GetString());
        Assert.Equal(0, verifyWs.Cell(3, 9).GetValue<int>());
        Assert.True(verifyWs.Cell(3, 9).HasComment);
        Assert.Contains("Tidak mengumpulkan", verifyWs.Cell(3, 9).GetComment().Text);

        Assert.Equal(1, verifyWs.Cell(4, 9).GetValue<int>());
        Assert.True(verifyWs.Cell(4, 9).HasComment);
        Assert.Contains("51424499", verifyWs.Cell(4, 9).GetComment().Text);
    }
}
