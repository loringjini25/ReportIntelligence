# Export Center

Open **Exports** from a change, investigation, rule history or the daily workspace. Select the intended scope and format. Download through the authenticated browser and store the file only in an approved location. Available formats are PDF, DOCX, XLSX, Markdown, JSON and plain text. Exports include timestamps and requesting identity.

The Excel checklist uses stable request, run and change IDs, filtered worksheets, frozen headers and readable widths. Investigation workbooks include code comparison, validation, review and evidence worksheets. PDF uses a monospaced Standard 14 font for code readability and may substitute unsupported glyphs. Use DOCX, XLSX, JSON or text when exact Unicode text matters. Textual exports and copied code are proposals or documentation for manual review.

DocumentFormat.OpenXml 3.5.1 (MIT) creates DOCX and XLSX. PdfPig 0.1.16 (Apache 2.0) provides PDF text extraction and generation. Both libraries build and audit under .NET 10. [Open XML SDK](https://www.nuget.org/packages/DocumentFormat.OpenXml/3.5.1) · [PdfPig](https://www.nuget.org/packages/PdfPig/0.1.16)
