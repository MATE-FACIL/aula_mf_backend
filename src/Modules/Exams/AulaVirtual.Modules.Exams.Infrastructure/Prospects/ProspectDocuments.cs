using AulaVirtual.Modules.Exams.Application.Prospects;
using ClosedXML.Excel;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace AulaVirtual.Modules.Exams.Infrastructure.Prospects;

/// <summary>Reads the bank template (.xlsx): first sheet, headers in row 1, blank rows skipped.</summary>
public sealed class ClosedXmlExcelImporter : IExcelImporter
{
    public ExcelImport Read(Stream stream)
    {
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheets.First();
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
        var lastColumn = sheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        if (lastRow < 1 || lastColumn < 1) return new ExcelImport([], []);

        var headers = new List<string>();
        for (var column = 1; column <= lastColumn; column++)
            headers.Add(NormalizeHeader(sheet.Cell(1, column).GetString()));

        var rows = new List<ImportedCells>();
        for (var row = 2; row <= lastRow; row++)
        {
            var cells = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var column = 0; column < headers.Count; column++)
            {
                if (headers[column].Length == 0) continue;
                cells[headers[column]] = sheet.Cell(row, column + 1).GetString().Trim();
            }
            if (cells.Values.All(value => value.Length == 0)) continue;
            rows.Add(new ImportedCells(row, cells));
        }

        return new ExcelImport(headers, rows);
    }

    private static string NormalizeHeader(string header) => ProspectText.Fold(header).Replace(' ', '_');
}

/// <summary>The one-page PDF of a prospect's result (SCRUM-87): summary, score, level, hits per level, strengths and weaknesses.</summary>
public sealed class QuestPdfReportGenerator : IReportPdfGenerator
{
    static QuestPdfReportGenerator()
    {
        // Community license: free for organizations under the revenue limit. The owner confirms the license choice.
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public byte[] Generate(ProspectReportData data) => Document.Create(container =>
    {
        container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(40);
            page.DefaultTextStyle(style => style.FontSize(11));

            page.Header().Text("Informe de diagnóstico de entrada").Bold().FontSize(18);

            page.Content().PaddingTop(12).Column(column =>
            {
                column.Spacing(6);
                column.Item().Text($"Alumno: {data.StudentName}");
                column.Item().Text($"Padre o tutor: {data.GuardianName}");
                column.Item().Text($"Etapa: {data.StageLabel} · grado {data.Grade}");
                column.Item().Text($"Colegio: {data.SchoolName} ({data.SchoolTypeLabel})");
                column.Item().PaddingTop(8).Text($"Puntaje: {data.Score} de 100").Bold().FontSize(14);
                column.Item().Text($"Nivel alcanzado: {data.LevelLabel}").Bold();

                column.Item().PaddingTop(8).Text("Aciertos por nivel").Bold();
                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn();
                        columns.ConstantColumn(90);
                    });
                    table.Header(header =>
                    {
                        header.Cell().Text("Nivel").Bold();
                        header.Cell().Text("Aciertos").Bold();
                    });
                    foreach (var level in data.Levels)
                    {
                        table.Cell().Text(level.Label);
                        table.Cell().Text($"{level.Correct} de {level.Total}");
                    }
                });

                column.Item().PaddingTop(8).Text("Fortalezas").Bold();
                column.Item().Text(data.Strengths.Count == 0 ? "Ninguna destacada en esta prueba." : string.Join("; ", data.Strengths));

                column.Item().PaddingTop(8).Text("Debilidades").Bold();
                column.Item().Text(data.Weaknesses.Count == 0 ? "Ninguna destacada en esta prueba." : string.Join("; ", data.Weaknesses));
            });

            page.Footer().AlignCenter().Text(text =>
            {
                text.Span("Generado el ");
                text.Span(data.GeneratedAt.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture));
                text.Span(" · página ");
                text.CurrentPageNumber();
            });
        });
    }).GeneratePdf();
}
