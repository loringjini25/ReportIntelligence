using Microsoft.SqlServer.TransactSql.ScriptDom;
using ReportIntelligence.Core;
using ReportIntelligence.Reporting;

namespace ReportIntelligence.SqlServer;

public static class SqlReferences
{
    public static IReadOnlyList<TechnicalReference> Parse(string sql)
    {
        if (sql.Length > TechnicalEvidence.MaxDefinition) throw new InvalidDataException("SQL exceeds the parser limit.");
        using var input = new StringReader(sql);
        var tree = new TSql160Parser(initialQuotedIdentifiers: true).Parse(input, out var errors);
        var visitor = new References();
        tree.Accept(visitor);
        if (errors.Count > 0)
            visitor.Items.Add(new(null, "SQL syntax coverage incomplete", "Parse diagnostic", Resolution.Unresolved,
                $"ScriptDom reported {errors.Count} parse error(s)."));
        return visitor.Items.Distinct().Take(500).ToArray();
    }

    private sealed class References : TSqlFragmentVisitor
    {
        public List<TechnicalReference> Items { get; } = [];
        public override void ExplicitVisit(NamedTableReference node) => Add(node.SchemaObject, "Table or view", node.StartLine);
        public override void ExplicitVisit(SchemaObjectFunctionTableReference node)
        {
            Add(node.SchemaObject, "Table-valued function", node.StartLine);
            base.ExplicitVisit(node);
        }
        public override void ExplicitVisit(ExecutableProcedureReference node)
        {
            var name = node.ProcedureReference?.ProcedureReference?.Name;
            if (name is null || name.BaseIdentifier.Value.Equals("sp_executesql", StringComparison.OrdinalIgnoreCase))
                Dynamic(node.StartLine);
            else
                Add(name, "Procedure", node.StartLine);
            base.ExplicitVisit(node);
        }
        public override void ExplicitVisit(ExecutableStringList node) => Dynamic(node.StartLine);
        public override void ExplicitVisit(FunctionCall node)
        {
            if (node.CallTarget is MultiPartIdentifierCallTarget target && target.MultiPartIdentifier.Identifiers.Count > 0)
            {
                var names = target.MultiPartIdentifier.Identifiers.Select(x => x.Value).Append(node.FunctionName.Value).ToArray();
                var external = names.Length > 2 ? string.Join(".", names[..^2]) : null;
                Items.Add(new(names[^2], names[^1], "Scalar function", external is null ? Resolution.Parsed : Resolution.External,
                    $"ScriptDom line {node.StartLine}", external));
            }
            base.ExplicitVisit(node);
        }
        public override void ExplicitVisit(OpenRowsetTableReference node) =>
            Items.Add(new(null, "OPENROWSET", "External access", Resolution.External, $"ScriptDom line {node.StartLine}"));

        private void Dynamic(int line) =>
            Items.Add(new(null, "Dynamic SQL", "Execution reference", Resolution.Dynamic, $"ScriptDom line {line}"));

        private void Add(SchemaObjectName name, string type, int line)
        {
            if (Items.Count >= 500) return;
            var external = string.Join(".", new[] { name.ServerIdentifier?.Value, name.DatabaseIdentifier?.Value }.OfType<string>());
            Items.Add(new(name.SchemaIdentifier?.Value, name.BaseIdentifier.Value, type,
                external.Length > 0 ? Resolution.External : Resolution.Parsed, $"ScriptDom line {line}", external.Length > 0 ? external : null));
        }
    }
}
