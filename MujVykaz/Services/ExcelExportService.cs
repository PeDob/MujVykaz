using ClosedXML.Excel;
using MujVykaz.Models;

namespace MujVykaz.Services;

public class ExcelExportService
{
    private readonly AttendanceService _attendance;

    public ExcelExportService(AttendanceService attendance)
    {
        _attendance = attendance;
    }

    public byte[] GenerateMonthExcel(int year, int month, List<WorkDay> days)
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add($"Výkaz {month:D2}-{year}");

        // Hlavička výkazu
        var monthTitle = new DateOnly(year, month, 1).ToString("MMMM yyyy");
        ws.Cell("A1").Value = $"Výkaz docházky – {monthTitle}";
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 14;

        ws.Cell("A2").Value = "Zaměstnanec:";
        ws.Cell("B2").Value = string.IsNullOrWhiteSpace(_attendance.Settings.UserName) ? "-" : _attendance.Settings.UserName;
        ws.Cell("D2").Value = "Osobní číslo:";
        ws.Cell("E2").Value = string.IsNullOrWhiteSpace(_attendance.Settings.PersonalNumber) ? "-" : _attendance.Settings.PersonalNumber;

        var monthlyFund = _attendance.GetMonthlyFundHours(year, month);
        var vacationHours = _attendance.GetMonthVacationHours(year, month);
        ws.Cell("A3").Value = "Měsíční fond (h):";
        ws.Cell("B3").Value = monthlyFund;
        ws.Cell("D3").Value = "Dovolená (h):";
        ws.Cell("E3").Value = vacationHours;

        ws.Range("A2:A3").Style.Font.Bold = true;
        ws.Range("D2:D3").Style.Font.Bold = true;

        // Záhlaví tabulky (řádek 5)
        int headerRow = 5;
        string[] headers = { "Datum", "Den", "Časy a aktivity", "Čistý čas (h)", "Čistý čas (hh:mm)", "CN", "Překročení hranice", "Poznámka", "Stav" };
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(headerRow, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#212529");
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }

        // Data jednotlivých dnů
        int row = headerRow + 1;
        foreach (var day in days)
        {
            var isWorkDay = _attendance.IsWorkDay(day.Date);
            var isHoliday = AttendanceService.IsCzechPublicHoliday(day.Date);
            var netSpan = _attendance.CalculateDayNetTime(day);

            ws.Cell(row, 1).Value = day.Date.ToString("dd.MM.yyyy");
            ws.Cell(row, 2).Value = isHoliday ? $"{day.Date:ddd} (Svátek)" : day.Date.ToString("dddd");

            // Časy a aktivity
            var activities = day.Blocks.Select(b =>
                $"{GetTypeLabel(b.Type)} {b.StartTime:HH:mm}-{(b.EndTime.HasValue ? b.EndTime.Value.ToString("HH:mm") : "...")}");
            ws.Cell(row, 3).Value = string.Join("; ", activities);

            // Hodiny (desetinné pro vzorce + formátovaný text)
            ws.Cell(row, 4).Value = Math.Round(netSpan.TotalHours, 2);
            ws.Cell(row, 4).Style.NumberFormat.Format = "0.00";
            ws.Cell(row, 5).Value = netSpan > TimeSpan.Zero ? $"{(int)netSpan.TotalHours}:{netSpan.Minutes:D2}" : "-";
            ws.Cell(row, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            // CN a hranice
            bool hasTrip = day.Blocks.Any(b => b.IsBusinessTrip || b.Type == EntryType.BusinessTrip);
            ws.Cell(row, 6).Value = hasTrip ? "ANO" : "";
            ws.Cell(row, 6).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            var borders = day.Blocks
                .Where(b => b.CrossedBorder)
                .Select(b => b.BorderCrossingTime.HasValue
                    ? $"{b.BorderCountry} ({b.BorderCrossingTime.Value:HH:mm})"
                    : b.BorderCountry);
            ws.Cell(row, 7).Value = string.Join(", ", borders);

            // Poznámky
            var notes = new List<string>();
            if (!string.IsNullOrWhiteSpace(day.Note)) notes.Add(day.Note);
            notes.AddRange(day.Blocks.Where(b => !string.IsNullOrWhiteSpace(b.Note)).Select(b => b.Note));
            ws.Cell(row, 8).Value = string.Join(" | ", notes);

            // Stav
            ws.Cell(row, 9).Value = GetStatusLabel(day.Status);

            // Podbarvení víkendů a svátků
            if (isHoliday)
            {
                ws.Range(row, 1, row, 9).Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF3CD");
            }
            else if (!isWorkDay)
            {
                ws.Range(row, 1, row, 9).Style.Fill.BackgroundColor = XLColor.FromHtml("#E9ECEF");
                ws.Range(row, 1, row, 9).Style.Font.FontColor = XLColor.DimGray;
            }

            row++;
        }

        // Součtový řádek
        int lastDataRow = row - 1;
        ws.Cell(row, 1).Value = "CELKEM";
        ws.Cell(row, 4).FormulaA1 = $"=SUM(D{headerRow + 1}:D{lastDataRow})";
        ws.Cell(row, 4).Style.NumberFormat.Format = "0.00";
        ws.Cell(row, 6).Value = "Saldo (h):";
        ws.Cell(row, 7).FormulaA1 = $"=D{row}-B3";
        ws.Cell(row, 7).Style.NumberFormat.Format = "+0.00;-0.00;0.00";

        var summaryRange = ws.Range(row, 1, row, 9);
        summaryRange.Style.Font.Bold = true;
        summaryRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#D1E7DD");
        summaryRange.Style.Border.TopBorder = XLBorderStyleValues.Double;

        // Ohraničení celé tabulky
        var tableRange = ws.Range(headerRow, 1, row, 9);
        tableRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        tableRange.Style.Border.OutsideBorder = XLBorderStyleValues.Medium;

        // Pevné šířky sloupců (bezpečné pro Blazor WASM)
        ws.Column(1).Width = 13;
        ws.Column(2).Width = 16;
        ws.Column(3).Width = 34;
        ws.Column(4).Width = 14;
        ws.Column(5).Width = 16;
        ws.Column(6).Width = 10;
        ws.Column(7).Width = 24;
        ws.Column(8).Width = 35;
        ws.Column(9).Width = 15;

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static string GetTypeLabel(EntryType type) => type switch
    {
        EntryType.Office => "Práce",
        EntryType.HomeOffice => "HO",
        EntryType.Vacation => "Dovolená",
        EntryType.Doctor => "Lékař",
        EntryType.BusinessTrip => "CN",
        EntryType.Break => "Pauza",
        _ => ""
    };

    private static string GetStatusLabel(ApprovalStatus status) => status switch
    {
        ApprovalStatus.Draft => "Rozpracováno",
        ApprovalStatus.Submitted => "Ke schválení",
        ApprovalStatus.Approved => "Schváleno",
        ApprovalStatus.Rejected => "Zamítnuto",
        _ => ""
    };
}