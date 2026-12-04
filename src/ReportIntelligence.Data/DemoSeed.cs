using Microsoft.EntityFrameworkCore;
using ReportIntelligence.Core;

namespace ReportIntelligence.Data;

public static class DemoSeed
{
    public static async Task InitializeAsync(WorkspaceDb db, CancellationToken cancellationToken)
    {
        await db.Database.EnsureCreatedAsync(cancellationToken);
        db.Investigations.AddRange(
            new()
            {
                Id = "RI-101", Title = "Weekly revenue shows a full-year comparison", ReportId = "weekly-revenue",
                Priority = 1, Status = ReviewStatus.Pending,
                OriginalMessage = "Every row in the weekly revenue matrix compares against the entire previous year.",
                Finding = "The exported Prior Year Revenue measure removes Calendar filters before setting the prior year. This drops the weekly filter in each row.",
                Before = "CALCULATE([Revenue], FILTER(ALL('Calendar'), 'Calendar'[Year] = MAX('Calendar'[Year]) - 1))",
                Proposed = "CALCULATE([Revenue], DATEADD('Calendar'[Date], -1, YEAR))",
                Validation = "With a marked, contiguous calendar, verify date-shifted weekly rows, year boundaries, and totals against a known fixture.",
                Risk = "Date alignment may differ from ISO week alignment, especially for week 53. Confirm which definition the business uses before changing the measure."
            },
            new()
            {
                Id = "RI-102", Title = "Classify RCI reservations as HOA", ReportId = "reservations",
                Priority = 2, Status = ReviewStatus.NeedsClarification,
                OriginalMessage = "Please classify RCI reservations as HOA starting on the approved effective date.",
                Finding = "The PBIP model groups channels by their source channel. The requested effective date and the field used to apply it are missing.",
                Validation = "Confirm the effective date and date field. Then test the day before, the effective date, and subsequent reservations.",
                Risk = "Applying the rule to historical periods could change published channel totals."
            },
            new()
            {
                Id = "RI-103", Title = "Department subtotals repeat the selected total", ReportId = "department-totals",
                Priority = 2, Status = ReviewStatus.Pending,
                OriginalMessage = "Every department shows the same subtotal when several departments are selected.",
                Finding = "The subtotal textbox is in the DepartmentGroup row but explicitly aggregates over the full DepartmentSales dataset.",
                Before = "=Sum(Fields!Amount.Value, \"DepartmentSales\")",
                Proposed = "=Sum(Fields!Amount.Value, \"DepartmentGroup\")",
                Validation = "Select two departments with different sums. Verify the subtotal in each row and reconcile the grand total. Repeat with one department.",
                Risk = "Confirm no layout outside DepartmentGroup uses the subtotal textbox."
            });
        await db.SaveChangesAsync(cancellationToken);
    }
}