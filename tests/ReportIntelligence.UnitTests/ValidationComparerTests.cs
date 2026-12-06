using ReportIntelligence.Application;
using ReportIntelligence.Core;
using Xunit;

namespace ReportIntelligence.UnitTests;

public sealed class ValidationComparerTests
{
    [Theory]
    [InlineData("10.05%", "10.00%", ValueKind.Percentage, true)]
    [InlineData("10.15", "10.00", ValueKind.Money, false)]
    [InlineData(null, "", ValueKind.Text, false)]
    [InlineData(null, null, ValueKind.Text, true)]
    [InlineData("2026-12-06", "2026-12-06", ValueKind.Date, true)]
    [InlineData("1.2", "1.2", ValueKind.Count, false)]
    public void ComparesTypedValues(string? expected, string? actual, ValueKind kind, bool matches) =>
        Assert.Equal(matches, ValidationComparer.Scalar(expected, actual, kind, .10m).Matches);

    [Fact]
    public void MatchesKeysRegardlessOfOrderAndSurfacesAllExceptions()
    {
        var expected = """
            [{"id":"OK","amount":1},{"id":"change","amount":2},{"id":"absent","amount":3},{"id":"duplicated","amount":4},{"id":"duplicated","amount":5}]
            """;
        var actual = """
            [{"key":"additional","value":5},{"key":"change","value":20},{"key":"OK","value":1},{"key":"duplicated","value":4}]
            """;
        var compared = ValidationComparer.Table(expected, actual, ["id"], new Dictionary<string,string>
            { ["id"] = "key", ["amount"] = "value" }, ValueKind.Number, 0);
        Assert.Equal(1, compared.Matching);
        Assert.Equal(1, compared.Changed);
        Assert.Equal(1, compared.Missing);
        Assert.Equal(1, compared.Additional);
        Assert.Equal(1, compared.Duplicate);
        Assert.False(compared.Matches);
    }
}
