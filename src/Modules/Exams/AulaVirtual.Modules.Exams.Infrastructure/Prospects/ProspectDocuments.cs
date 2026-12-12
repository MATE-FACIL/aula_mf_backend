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

/// <summary>
/// The parent's report (SCRUM-87): a presentable PDF to share on WhatsApp. Page 1 has the score, the level reached and
/// one bar chart with the hits of each level. Then the detail of every question, grouped by level, with the answer given,
/// the correct answer and whether it was unanswered.
/// </summary>
public sealed class QuestPdfReportGenerator : IReportPdfGenerator
{
    private const string Navy = "#0F172A";
    private const string Ink = "#1E293B";
    private const string Muted = "#64748B";
    private const string Track = "#E2E8F0";
    private const string Soft = "#F8FAFC";
    private const string Right = "#15803D";
    private const string Wrong = "#B91C1C";

    private static readonly byte[]? Logo = LoadLogo();

    static QuestPdfReportGenerator()
    {
        // Community license: free for organizations under the revenue limit. The owner confirms the license choice.
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public byte[] Generate(ProspectReportData data)
    {
        var review = data.Review;
        var answered = review.Count(item => item.Selected is not null);
        var unanswered = review.Count - answered;

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(style => style.FontSize(10).FontColor(Ink));

                page.Header().PaddingBottom(6).Row(row =>
                {
                    row.RelativeItem().Text("Mate Fácil Academy · Diagnóstico de entrada").FontSize(9).FontColor(Muted);
                    row.RelativeItem().AlignRight().Text($"Alumno: {data.StudentName}").FontSize(9).FontColor(Muted);
                });

                page.Content().Column(column =>
                {
                    column.Spacing(14);

                    column.Item().Row(row =>
                    {
                        if (Logo is not null) row.ConstantItem(120).Height(46).Image(Logo).FitArea();
                        row.RelativeItem().PaddingLeft(14).AlignMiddle().Column(title =>
                        {
                            title.Item().Text("Informe del diagnóstico de entrada").FontSize(18).Bold().FontColor(Navy);
                            title.Item().Text("Resultado de la prueba de tu hijo o hija y en qué nivel se encuentra.").FontSize(10).FontColor(Muted);
                        });
                    });

                    column.Item().Background(Soft).Border(1).BorderColor(Track).Padding(12).Row(row =>
                    {
                        row.RelativeItem().Column(info =>
                        {
                            info.Item().Text("Alumno o alumna").FontSize(8).FontColor(Muted);
                            info.Item().Text(data.StudentName).FontSize(14).Bold();
                            info.Item().PaddingTop(4).Text($"{data.StageLabel} · {data.Grade}.º de grado · {data.SchoolTypeLabel}").FontSize(9);
                            info.Item().Text(data.SchoolName).FontSize(9).FontColor(Muted);
                        });
                        row.RelativeItem().Column(info =>
                        {
                            info.Item().Text("Padre o tutor").FontSize(8).FontColor(Muted);
                            info.Item().Text(data.GuardianName).FontSize(11).Bold();
                            info.Item().PaddingTop(4).Text($"Fecha del informe: {data.GeneratedAt:dd/MM/yyyy}").FontSize(9);
                        });
                    });

                    column.Item().Row(row =>
                    {
                        var level = LevelColor(data.LevelCode);
                        row.RelativeItem().Background(Navy).Padding(14).Column(score =>
                        {
                            score.Item().Text("PUNTAJE").FontSize(9).FontColor("#CBD5E1").Bold();
                            score.Item().Text(text =>
                            {
                                text.Span($"{data.Score}").FontSize(40).Bold().FontColor("#FFFFFF");
                                text.Span(" / 100").FontSize(14).FontColor("#CBD5E1");
                            });
                            score.Item().Text($"{answered} de {review.Count} preguntas respondidas").FontSize(9).FontColor("#CBD5E1");
                        });
                        row.ConstantItem(12);
                        row.RelativeItem().Background(level).Padding(14).Column(lvl =>
                        {
                            lvl.Item().Text("NIVEL ALCANZADO").FontSize(9).FontColor("#FFFFFF").Bold();
                            lvl.Item().Text(data.LevelLabel).FontSize(26).Bold().FontColor("#FFFFFF");
                            lvl.Item().PaddingTop(4).Text(ReadingOf(data.LevelCode)).FontSize(9).FontColor("#FFFFFF");
                        });
                    });

                    column.Item().Column(chart =>
                    {
                        chart.Spacing(7);
                        chart.Item().Text("Aciertos por nivel").FontSize(12).Bold().FontColor(Navy);
                        foreach (var level in data.Levels)
                        {
                            chart.Item().Row(row =>
                            {
                                row.ConstantItem(170).AlignMiddle().Text(text => { text.Span(level.Label).FontSize(10).Bold(); text.Span($"   {level.Correct} de {level.Total} aciertos").FontSize(9).FontColor(Muted); });
                                row.RelativeItem().Height(16).Background(Track).Row(bar =>
                                {
                                    if (level.Correct > 0) bar.RelativeItem(level.Correct).Background(LevelColor(level.Code));
                                    if (level.Total - level.Correct > 0) bar.RelativeItem(level.Total - level.Correct);
                                });
                                
                            });
                        }
                    });

                    column.Item().Border(1).BorderColor(Track).Padding(10).Column(scale =>
                    {
                        scale.Spacing(3);
                        scale.Item().Text("Cómo se calcula el nivel").FontSize(10).Bold();
                        scale.Item().Text("Cada pregunta correcta vale 5 puntos (20 preguntas, 100 puntos). Según el puntaje:").FontSize(9).FontColor(Muted);
                        scale.Item().Text(text =>
                        {
                            text.Span("0 a 25: Prebásico   ·   26 a 50: Básico   ·   51 a 75: Intermedio   ·   76 a 100: Avanzado").FontSize(9);
                        });
                    });

                    column.Item().PageBreak();

                    column.Item().Text("Detalle de cada pregunta").FontSize(14).Bold().FontColor(Navy);
                    column.Item().Text($"Respondidas: {answered} · Sin responder: {unanswered}").FontSize(9).FontColor(Muted);

                    foreach (var code in data.Levels.Select(level => level.Code))
                    {
                        var label = data.Levels.First(level => level.Code == code);
                        var items = review.Where(item => item.Level == code).ToArray();
                        if (items.Length == 0) continue;
                        var blank = items.Count(item => item.Selected is null);

                        column.Item().PaddingTop(10).Background(LevelColor(code)).Padding(8).Text(text => { text.Span(label.Label).FontSize(12).Bold().FontColor("#FFFFFF"); text.Span($"   {label.Correct} de {label.Total} aciertos · {blank} sin responder").FontSize(9).FontColor("#FFFFFF"); });

                        column.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.ConstantColumn(26);
                                columns.RelativeColumn(4);
                                columns.RelativeColumn(2);
                                columns.RelativeColumn(2);
                                columns.ConstantColumn(78);
                            });

                            table.Header(header =>
                            {
                                header.Cell().Background(Track).Padding(4).Text("N.º").Bold().FontSize(9);
                                header.Cell().Background(Track).Padding(4).Text("Pregunta").Bold().FontSize(9);
                                header.Cell().Background(Track).Padding(4).Text("Respondió").Bold().FontSize(9);
                                header.Cell().Background(Track).Padding(4).Text("Correcta").Bold().FontSize(9);
                                header.Cell().Background(Track).Padding(4).Text("Resultado").Bold().FontSize(9);
                            });

                            foreach (var item in items)
                            {
                                var given = item.Selected is { } chosen ? item.Options[chosen] : "Sin responder";
                                var correct = item.Options[item.CorrectOption];
                                var (resultText, resultColor) = item.Selected is null
                                    ? ("Sin responder", Muted)
                                    : item.IsCorrect ? ("Acierto", Right) : ("Error", Wrong);

                                table.Cell().BorderBottom(1).BorderColor(Track).Padding(4).Text(item.Number.ToString());
                                table.Cell().BorderBottom(1).BorderColor(Track).Padding(4).Text(item.Statement);
                                table.Cell().BorderBottom(1).BorderColor(Track).Padding(4).Text(given).FontColor(item.Selected is null ? Muted : Ink);
                                table.Cell().BorderBottom(1).BorderColor(Track).Padding(4).Text(correct).FontColor(Right);
                                table.Cell().BorderBottom(1).BorderColor(Track).Padding(4).Text(resultText).Bold().FontColor(resultColor);
                            }
                        });
                    }
                });

                page.Footer().AlignCenter().Text(text =>
                {
                    text.Span("Informe confidencial para el padre o tutor · página ").FontSize(8).FontColor(Muted);
                    text.CurrentPageNumber().FontSize(8).FontColor(Muted);
                    text.Span(" de ").FontSize(8).FontColor(Muted);
                    text.TotalPages().FontSize(8).FontColor(Muted);
                });
            });
        }).GeneratePdf();
    }

    private static string LevelColor(string code) => code switch
    {
        "prebasic" => "#E0527A",
        "basic" => "#D97706",
        "intermediate" => "#2563EB",
        "advanced" => "#059669",
        _ => Muted
    };

    /// <summary>A short reading for the family. Plain language; the academic team reviews these texts.</summary>
    private static string ReadingOf(string code) => code switch
    {
        "prebasic" => "Está en el nivel inicial. Conviene reforzar las operaciones básicas antes de avanzar.",
        "basic" => "Maneja las operaciones y conceptos básicos. Conviene reforzar fracciones, geometría y cálculos con números grandes.",
        "intermediate" => "Domina buena parte de los conceptos básicos y resuelve problemas de varios pasos. Conviene reforzar mínimo común múltiplo, promedios y áreas.",
        _ => "Muestra dominio de los conceptos más exigentes de la prueba: ecuaciones, proporciones y geometría."
    };

    private static byte[]? LoadLogo()
    {
        using var stream = typeof(QuestPdfReportGenerator).Assembly.GetManifestResourceStream("logo-matefacil.png");
        if (stream is null) return null;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
