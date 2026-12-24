using System.IO.Compression;
using TRRCMS.Application.Common.Files;
using Xunit;

namespace TRRCMS.Tests.Files;

public class FileTypesTests
{
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private static readonly Guid Id = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private static MemoryStream Zip(params string[] entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var entry in entries)
                archive.CreateEntry(entry);
        stream.Position = 0;
        return stream;
    }

    [Theory]
    [InlineData("كشف.xlsx", "application/octet-stream", "كشف.xlsx")]
    [InlineData("كشف.XLSX", null, "كشف.XLSX")]
    [InlineData("", "application/octet-stream", "aaaaaaaa-0000-0000-0000-000000000001.xlsx")]
    [InlineData(null, "", "aaaaaaaa-0000-0000-0000-000000000001.xlsx")]
    [InlineData("كشف", "application/octet-stream", "كشف.xlsx")]
    public void Excel_file_keeps_its_type_whatever_was_stored(string? name, string? storedMime, string expectedName)
    {
        using var content = Zip("[Content_Types].xml", "_rels/.rels", "xl/workbook.xml");

        Assert.Equal((expectedName, Xlsx), FileTypes.Describe(name, storedMime, Id, content));
        Assert.Equal(0, content.Position);
    }

    [Theory]
    [InlineData("word/document.xml", ".docx")]
    [InlineData("ppt/presentation.xml", ".pptx")]
    [InlineData("photos/1.jpg", ".zip")]
    public void Zip_based_files_are_told_apart_by_content(string entry, string extension)
    {
        using var content = Zip(entry);
        Assert.Equal(Id + extension, FileTypes.Describe(null, null, Id, content).FileName);
    }

    [Fact]
    public void Damaged_or_unknown_content_is_still_served()
    {
        using var damagedZip = new MemoryStream("PK\x03\x04 not really"u8.ToArray());
        Assert.Equal((Id + ".zip", "application/zip"), FileTypes.Describe(null, null, Id, damagedZip));

        using var unknown = new MemoryStream(new byte[] { 1, 2, 3 });
        Assert.Equal((Id.ToString(), FileTypes.Unknown), FileTypes.Describe(null, null, Id, unknown));

        using var empty = new MemoryStream();
        Assert.Equal((Id.ToString(), FileTypes.Unknown), FileTypes.Describe(" ", null, Id, empty));
    }

    [Fact]
    public void Known_stored_type_is_kept_and_completes_a_missing_extension()
    {
        using var content = new MemoryStream(new byte[] { 1, 2, 3 });
        Assert.Equal(("id.pdf", "application/pdf"), FileTypes.Describe("id.pdf", "application/pdf", Id, content));
        Assert.Equal((Id + ".pdf", "application/pdf"), FileTypes.Describe(null, "application/pdf", Id, content));
    }
}
