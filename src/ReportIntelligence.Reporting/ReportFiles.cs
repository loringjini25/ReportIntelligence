using System.Text;
using System.Text.Json;
using ReportIntelligence.Core;

namespace ReportIntelligence.Reporting;

public static class ReportFiles
{
    public const int MaximumDefinitionBytes = 1_048_576;
    public const int MaximumEvidence = 24;
    private const int MaximumDetail = 320;

    public static byte[] ReadDefinition(string path)
    {
        using var file = File.OpenRead(path);
        var buffer = new byte[MaximumDefinitionBytes + 1];
        var length = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length > MaximumDefinitionBytes)
        {
            throw new InvalidDataException("The definition exceeds the inspection size limit.");
        }

        return buffer[..length];
    }

    public static JsonDocument ReadJson(string path) =>
        JsonDocument.Parse(ReadDefinition(path), new JsonDocumentOptions { MaxDepth = 32 });

    public static string ReadText(string path) => new UTF8Encoding(false, true).GetString(ReadDefinition(path));

    public static Evidence Item(string kind, string name, string detail) =>
        new(kind, Limit(name), Limit(detail));

    private static string Limit(string value) => value.Length <= MaximumDetail ? value : value[..(MaximumDetail - 1)] + "…";
}