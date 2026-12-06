using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using ReportIntelligence.AI;
using ReportIntelligence.Data;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace ReportIntelligence.Web;

public static class DeveloperDocuments
{
    public const int MaxUpload = 1_000_000;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const int MaxText = 60_000;
    private static readonly XmlReaderSettings SafeXml = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 4_000_000
    };

    public static async Task<(string Format, string Text, string Fingerprint, bool Incomplete)> ExtractAsync(IFormFile file, CancellationToken token)
    {
        if (file.Length is < 1 or > MaxUpload) throw new InvalidDataException("Select a supported file of up to 1 MB.");
        var format = Path.GetExtension(file.FileName).TrimStart('.').ToLowerInvariant();
        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream((int)file.Length);
        await stream.CopyToAsync(buffer, token);
        if (buffer.Length is < 1 or > MaxUpload) throw new InvalidDataException("The file exceeds the upload limit.");
        var bytes = buffer.ToArray();
        string text;
        var incomplete = false;
        try
        {
            switch (format)
            {
                case "docx" or "xlsx":
                    (text, incomplete) = OfficeText(bytes, format, token);
                    break;
                case "pdf":
                    if (bytes.AsSpan().IndexOf("%PDF-"u8) != 0) throw new InvalidDataException();
                    using (var doc = PdfDocument.Open(bytes))
                    {
                        var result = new StringBuilder();
                        incomplete = doc.NumberOfPages > 20;
                        foreach (var page in doc.GetPages().Take(20))
                        {
                            token.ThrowIfCancellationRequested();
                            var pageText = ContentOrderTextExtractor.GetText(page);
                            if (string.IsNullOrWhiteSpace(pageText)) incomplete = true;
                            result.AppendLine(pageText);
                            if (result.Length <= MaxText) continue;
                            incomplete = true;
                            break;
                        }
                        text = result.ToString();
                    }
                    incomplete = true;
                    break;
                case "txt" or "md" or "sql" or "xml" or "json":
                    text = Utf8.GetString(bytes).TrimStart('\uFEFF');
                    if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) throw new InvalidDataException();
                    if (format == "xml")
                    {
                        using var xml = XmlReader.Create(new StringReader(text), SafeXml);
                        while (xml.Read()) token.ThrowIfCancellationRequested();
                    }
                    if (format == "json")
                    {
                        using var doc = JsonDocument.Parse(text, new() { MaxDepth = 32, AllowDuplicateProperties = false });
                    }
                    break;
                default: throw new InvalidDataException();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException and not StackOverflowException)
        {
            throw new InvalidDataException("The file is unsupported, malformed or could not be extracted within the configured limits.");
        }
        incomplete |= text.Length > MaxText || string.IsNullOrWhiteSpace(text);
        if (string.IsNullOrWhiteSpace(text)) text = "[No searchable text was extracted]";
        return (format, text[..Math.Min(text.Length, MaxText)], Convert.ToHexString(SHA256.HashData(bytes)), incomplete);
    }

    private static (string Text, bool Incomplete) OfficeText(byte[] bytes, string format, CancellationToken token)
    {
        using var buffer = new MemoryStream(bytes);
        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
        if (archive.Entries.Count > 120 || archive.Entries.Sum(x => x.Length) > 8_000_000 ||
            archive.Entries.Any(x => x.FullName.Contains("vbaProject", StringComparison.OrdinalIgnoreCase) ||
                x.FullName.Contains("/embeddings/", StringComparison.OrdinalIgnoreCase) ||
                x.FullName.Split('/').Contains("..")))
            throw new InvalidDataException();
        var entries = archive.Entries.ToDictionary(x => x.FullName, StringComparer.Ordinal);
        var container = format == "docx" ? "word/document.xml" : "xl/workbook.xml";
        if (!entries.ContainsKey(container)) throw new InvalidDataException();
        var incomplete = archive.Entries.Any(x => x.FullName is var p &&
            (p.Contains("/media/", StringComparison.Ordinal) || p.Contains("/externalLinks/", StringComparison.Ordinal) ||
             p.StartsWith("word/header", StringComparison.Ordinal) || p.StartsWith("word/footer", StringComparison.Ordinal) ||
             p.StartsWith("word/comments", StringComparison.Ordinal) || p.StartsWith("word/footnotes", StringComparison.Ordinal)));
        foreach (var relationship in archive.Entries.Where(x => x.FullName.EndsWith(".rels", StringComparison.Ordinal)))
            if (Read(relationship).Descendants().Any(x => string.Equals((string?)x.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)))
                incomplete = true;
        if (format == "docx")
        {
            XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var doc = Read(entries[container]);
            incomplete |= doc.Descendants(word + "instrText").Any() || doc.Descendants(word + "altChunk").Any();
            return (string.Join('\n', doc.Descendants(word + "p").Select(x => string.Concat(x.Descendants(word + "t").Select(y => y.Value)))), incomplete);
        }
        XNamespace sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var shared = entries.TryGetValue("xl/sharedStrings.xml", out var strings)
            ? Read(strings).Descendants(sheet + "si").Select(x => string.Concat(x.Descendants(sheet + "t").Select(t => t.Value))).ToArray() : [];
        var text = new StringBuilder();
        foreach (var entry in archive.Entries.Where(x => x.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) &&
                     x.FullName.EndsWith(".xml", StringComparison.Ordinal)))
        {
            token.ThrowIfCancellationRequested();
            text.AppendLine(Path.GetFileNameWithoutExtension(entry.FullName));
            foreach (var row in Read(entry).Descendants(sheet + "row"))
            {
                foreach (var cell in row.Elements(sheet + "c"))
                {
                    if (cell.Element(sheet + "f") is not null) { incomplete = true; continue; }
                    var value = cell.Element(sheet + "v")?.Value ?? string.Concat(cell.Descendants(sheet + "t").Select(x => x.Value));
                    if ((string?)cell.Attribute("t") == "s" && int.TryParse(value, out var index) && index >= 0 && index < shared.Length) value = shared[index];
                    text.Append(value).Append('\t');
                }
                text.AppendLine();
                if (text.Length > MaxText) return (text.ToString(), true);
            }
        }
        return (text.ToString(), incomplete);

        XDocument Read(ZipArchiveEntry part)
        {
            using var source = part.Open();
            using var reader = XmlReader.Create(source, SafeXml);
            return XDocument.Load(reader);
        }
    }

    public static string? MediaType(string format) => format switch
    {
        "json" => "application/json", "md" => "text/markdown", "txt" => "text/plain", "pdf" => "application/pdf",
        "docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", _ => null
    };

    public static byte[] Render(ExportDataset report, string format, string actor, DateTimeOffset created)
    {
        var lines = report.Lines.Prepend(report.Title).Append($"Exported {created:u} by {actor}").Select(Sanitize).ToArray();
        return format switch
        {
            "txt" => Encoding.UTF8.GetBytes(string.Join('\n', lines)),
            "md" => Encoding.UTF8.GetBytes("# " + report.Title + "\n\n" + string.Join('\n', lines.Select(x => string.Join('\n',
                x.Split('\n').Select(line => "    " + line))))),
            "json" => SafeJson(new { report.Title, ExportedAt = created, ExportedBy = actor, Data = report.Content }),
            "docx" => Word(lines),
            "xlsx" => Spreadsheet(report, actor, created),
            "pdf" => Pdf(lines),
            _ => throw new InvalidDataException("Select an export format.")
        };
    }

    private static byte[] SafeJson(object payload)
    {
        var original = JsonSerializer.SerializeToElement(payload, RecommendationContract.Json);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new() { Indented = true })) Copy(original, writer);
        return buffer.ToArray();

        static void Copy(JsonElement element, Utf8JsonWriter writer)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var member in element.EnumerateObject()) { writer.WritePropertyName(Sanitize(member.Name)); Copy(member.Value, writer); }
                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var child in element.EnumerateArray()) Copy(child, writer);
                    writer.WriteEndArray();
                    break;
                case JsonValueKind.String: writer.WriteStringValue(Sanitize(element.GetString()!)); break;
                default: element.WriteTo(writer); break;
            }
        }
    }

    private static string Sanitize(string value) => new(AiProcessingPolicy.Redact(value)
        .Where(c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c)).ToArray());

    private static byte[] Word(string[] lines)
    {
        using var buffer = new MemoryStream();
        using (var document = WordprocessingDocument.Create(buffer, WordprocessingDocumentType.Document))
        {
            var part = document.AddMainDocumentPart();
            var body = new W.Body();
            foreach (var (line, index) in lines.SelectMany(x => x.Replace("\r", "", StringComparison.Ordinal).Split('\n')).Select((x, i) => (x,i)))
            {
                var run = new W.Run(new W.RunProperties(new W.RunFonts { Ascii = "Consolas" }, new W.FontSize { Val = index == 0 ? "32" : "20" }),
                    new W.Text(line) { Space = SpaceProcessingModeValues.Preserve });
                body.Append(new W.Paragraph(run));
            }
            part.Document = new W.Document(body);
        }
        return buffer.ToArray();
    }

    private static byte[] Spreadsheet(ExportDataset report, string actor, DateTimeOffset created)
    {
        using var buffer = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(buffer, SpreadsheetDocumentType.Workbook))
        {
            var book = document.AddWorkbookPart();
            var collection = new S.Sheets();
            book.Workbook = new S.Workbook(collection);
            var tables = report.Tables.Count == 0
                ? new Dictionary<string, string[][]> { ["Overview"] = [["Detail"], .. report.Lines.Select(x => new[] { x })] } : report.Tables;
            uint id = 1;
            foreach (var (name, table) in tables.Prepend(new KeyValuePair<string, string[][]>("Export", [["Title", report.Title], ["Created", created.ToString("u")], ["Actor", actor]])))
            {
                var part = book.AddNewPart<WorksheetPart>();
                var sheet = new S.SheetData();
                foreach (var row in table)
                    sheet.Append(new S.Row(row.Select(value => new S.Cell
                    {
                        DataType = S.CellValues.InlineString,
                        InlineString = new S.InlineString(new S.Text(Sanitize(value)) { Space = SpaceProcessingModeValues.Preserve })
                    })));
                var last = (char)('A' + Math.Clamp(table[0].Length - 1, 0, 25));
                part.Worksheet = new S.Worksheet(new S.SheetViews(new S.SheetView(new S.Pane
                {
                    VerticalSplit = 1, TopLeftCell = "A2", ActivePane = S.PaneValues.BottomLeft, State = S.PaneStateValues.Frozen
                }) { WorkbookViewId = 0 }), new S.Columns(new S.Column { Min = 1, Max = (uint)table[0].Length, Width = 28, CustomWidth = true }),
                    sheet, new S.AutoFilter { Reference = $"A1:{last}{table.Length}" });
                collection.Append(new S.Sheet { Name = name, Id = book.GetIdOfPart(part), SheetId = id++ });
            }
        }
        return buffer.ToArray();
    }

    private static byte[] Pdf(string[] lines)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Courier);
        var page = builder.AddPage(PageSize.A4);
        var y = 790;
        foreach (var line in lines.SelectMany(x => x.Replace("\r", "", StringComparison.Ordinal).Replace("\t", "    ", StringComparison.Ordinal).Split('\n')))
        {
            var glyphs = line.Select(c => c is >= ' ' and <= '~' or >= '\u00A0' and <= '\u00FF' ? c : '?').ToArray();
            var spans = glyphs.Length == 0 ? new[] { Array.Empty<char>() } : glyphs.Chunk(96);
            foreach (var chunk in spans)
            {
                if (y < 45) { page = builder.AddPage(PageSize.A4); y = 790; }
                if (chunk.Length > 0) page.AddText(new string(chunk), 9, new PdfPoint(36, y), font);
                y -= 13;
            }
        }
        return builder.Build();
    }
}
