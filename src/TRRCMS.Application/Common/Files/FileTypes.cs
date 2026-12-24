using System.IO.Compression;

namespace TRRCMS.Application.Common.Files;

/// <summary>
/// The file types the system stores, and how to name and serve them. Tablet packages accept any
/// attachment and sometimes leave its name blank, so the type is read from the content when the
/// name does not tell it.
/// </summary>
public static class FileTypes
{
    public const string Unknown = "application/octet-stream";

    private static readonly Dictionary<string, string> MimeByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
        [".heic"] = "image/heic",
        [".pdf"] = "application/pdf",
        [".doc"] = "application/msword",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".xlsm"] = "application/vnd.ms-excel.sheet.macroEnabled.12",
        [".ppt"] = "application/vnd.ms-powerpoint",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".csv"] = "text/csv",
        [".txt"] = "text/plain",
        [".zip"] = "application/zip",
        [".mp3"] = "audio/mpeg",
        [".wav"] = "audio/wav",
        [".ogg"] = "audio/ogg",
        [".m4a"] = "audio/mp4",
        [".aac"] = "audio/aac",
        [".mp4"] = "audio/mp4"
    };

    public static string MimeFromName(string? fileName) =>
        MimeByExtension.GetValueOrDefault(Path.GetExtension(fileName ?? string.Empty), Unknown);

    /// <summary>The stored type, unless it is missing or "unknown" and the file name tells better.</summary>
    public static string EffectiveMime(string? storedMime, string? fileName) =>
        IsUnknown(storedMime) ? MimeFromName(fileName) : storedMime!;

    /// <summary>
    /// File name (always with a usable extension when the type can be recognised) and MIME type to
    /// serve a stored file with. <paramref name="content"/> must be seekable; its position is restored.
    /// </summary>
    public static (string FileName, string MimeType) Describe(
        string? originalFileName, string? storedMime, Guid documentId, Stream content)
    {
        var name = string.IsNullOrWhiteSpace(originalFileName) ? documentId.ToString() : originalFileName.Trim();

        if (MimeFromName(name) != Unknown)
            return (name, EffectiveMime(storedMime, name));

        var extension = ExtensionFromContent(content) ?? ExtensionFromMime(storedMime);
        return extension is null
            ? (name, IsUnknown(storedMime) ? Unknown : storedMime!)
            : (name + extension, MimeByExtension[extension]);
    }

    private static bool IsUnknown(string? mime) =>
        string.IsNullOrWhiteSpace(mime) || string.Equals(mime, Unknown, StringComparison.OrdinalIgnoreCase);

    private static string? ExtensionFromMime(string? mime) =>
        IsUnknown(mime) ? null : MimeByExtension.FirstOrDefault(e => string.Equals(e.Value, mime, StringComparison.OrdinalIgnoreCase)).Key;

    private static string? ExtensionFromContent(Stream content)
    {
        var start = content.Position;
        try
        {
            var header = new byte[12];
            var length = content.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            var bytes = header.AsSpan(0, length);

            if (bytes.StartsWith("%PDF"u8)) return ".pdf";
            if (bytes.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return ".jpg";
            if (bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 })) return ".png";
            if (bytes.StartsWith("GIF8"u8)) return ".gif";
            if (length == 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].SequenceEqual("WEBP"u8)) return ".webp";
            if (bytes.StartsWith("PK\x03\x04"u8))
            {
                content.Position = start;
                return ExtensionFromZip(content);
            }
            return null;
        }
        finally
        {
            content.Position = start;
        }
    }

    /// <summary>Office files are zip archives; the folder inside tells which one.</summary>
    private static string ExtensionFromZip(Stream content)
    {
        try
        {
            using var archive = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.StartsWith("xl/", StringComparison.OrdinalIgnoreCase)) return ".xlsx";
                if (entry.FullName.StartsWith("word/", StringComparison.OrdinalIgnoreCase)) return ".docx";
                if (entry.FullName.StartsWith("ppt/", StringComparison.OrdinalIgnoreCase)) return ".pptx";
            }
        }
        catch (InvalidDataException)
        {
            // Not a readable archive: served as what its first bytes say
        }
        return ".zip";
    }
}
