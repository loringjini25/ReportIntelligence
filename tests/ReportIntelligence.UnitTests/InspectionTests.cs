using System.Text;
using System.Xml;
using ReportIntelligence.Core;
using ReportIntelligence.PowerBI;
using ReportIntelligence.Reporting;
using ReportIntelligence.SSRS;
using Xunit;

namespace ReportIntelligence.UnitTests;

public sealed class InspectionTests
{
    [Fact]
    public void RdlExtractsParametersGroupsAndCommands()
    {
        using var fixture = new Fixture("""
            <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
              <ReportParameters><ReportParameter Name="Department"><DataType>String</DataType></ReportParameter></ReportParameters>
              <DataSets><DataSet Name="Sales"><Query><CommandText>SELECT Amount FROM Sales</CommandText></Query></DataSet></DataSets>
              <Group Name="DepartmentGroup"><GroupExpressions><GroupExpression>=Fields!Department.Value</GroupExpression></GroupExpressions></Group>
              <Textbox Name="Subtotal"><TextRun><Value>=Sum(Fields!Amount.Value)</Value></TextRun></Textbox>
            </Report>
            """);
        var result = new RdlInspector().Inspect(Summary(ReportFormat.RDL), fixture.Path);
        Assert.Contains(new Evidence("Dataset", "Sales", "SELECT Amount FROM Sales"), result.Evidence);
        Assert.Contains(new Evidence("Parameter", "Department", "String"), result.Evidence);
        Assert.Contains(new Evidence("Group", "DepartmentGroup", "=Fields!Department.Value"), result.Evidence);
        Assert.Contains(new Evidence("Expression", "Subtotal", "=Sum(Fields!Amount.Value)"), result.Evidence);
    }

    [Fact]
    public void RdlRejectsDtdAndExternalEntities()
    {
        using var fixture = new Fixture("""
            <!DOCTYPE Report [<!ENTITY local SYSTEM "file:///sensitive.txt">]>
            <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">&local;</Report>
            """);
        Assert.Throws<XmlException>(() => new RdlInspector().Inspect(Summary(ReportFormat.RDL), fixture.Path));
    }

    [Fact]
    public void RdlOmitsEmbeddedConnectionStrings()
    {
        using var fixture = new Fixture("""
            <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
              <DataSources><DataSource Name="Test"><ConnectionProperties>
                <ConnectString>synthetic-restricted-marker</ConnectString>
              </ConnectionProperties></DataSource></DataSources>
            </Report>
            """);
        var item = Assert.Single(new RdlInspector().Inspect(Summary(ReportFormat.RDL), fixture.Path).Evidence);
        Assert.Equal(new Evidence("Data source", "Test", "Embedded source"), item);
    }

    [Fact]
    public void RdlRejectsOversizedDefinitions()
    {
        using var fixture = new Fixture(new string('a', ReportFiles.MaximumDefinitionBytes + 1));
        Assert.Throws<InvalidDataException>(() => new RdlInspector().Inspect(Summary(ReportFormat.RDL), fixture.Path));
    }

    [Fact]
    public void PbixReportsExportCoverageAndBoundsTheEvidence()
    {
        var piece = "{\"kind\":\"Measure\",\"component\":\"Revenue\",\"detail\":\"" + new string('x', 350) + "\"}";
        using var fixture = new Fixture("{\"evidence\":[" + string.Join(",", Enumerable.Repeat(piece, 26)) + "]}");
        var result = new PbixExportInspector().Inspect(Summary(ReportFormat.PBIX), fixture.Path);
        Assert.Equal(ReportFiles.MaximumEvidence, result.Evidence.Count);
        Assert.All(result.Evidence, x => Assert.True(x.Detail.Length <= 320));
        Assert.Contains(result.Limitations, x => x.Contains("PBIX binary", StringComparison.Ordinal));
    }

    [Fact]
    public void PbipReferencesAreEvidenceAndNeverUsedAsPaths()
    {
        using var project = new Fixture("""{"artifacts":[{"report":{"path":"../../unavailable.Report"}}]}""");
        using var page = new Fixture("""{"displayName":"Reporting page"}""");
        using var model = new Fixture("table Demo\n    measure Count = COUNTROWS(Demo)");
        var result = new PbipInspector().Inspect(Summary(ReportFormat.PBIP), project.Path, page.Path, model.Path);
        Assert.Contains(new Evidence("Project reference", "Report artifact", "../../unavailable.Report"), result.Evidence);
        Assert.Contains(new Evidence("PBIR page", "Reporting page", "Page definition"), result.Evidence);
        Assert.Contains(result.Evidence, x => x.Detail == "measure Count = COUNTROWS(Demo)");
    }

    private static ReportSummary Summary(ReportFormat format) => new("demo", "Test report", format, "Test fixture");

    private sealed class Fixture : IDisposable
    {
        public string Path { get; } = System.IO.Path.GetTempFileName();

        public Fixture(string body) => File.WriteAllText(Path, body, new UTF8Encoding(false));
        public void Dispose() => File.Delete(Path);
    }
}