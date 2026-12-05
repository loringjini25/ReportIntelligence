CREATE PROCEDURE demo.GetDepartmentTotals @Period int
AS
SELECT Label, SUM(Amount) AS Total FROM demo.UnitSales GROUP BY Label;
