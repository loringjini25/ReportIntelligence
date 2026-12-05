using System.Data;
using System.Data.Common;
using System.Globalization;

namespace ReportIntelligence.Reporting;

// Provider-owned catalog statements only. All request and configuration values are bound.
public sealed class CatalogReader(Func<TechnicalProfile, DbConnection> create)
{
    public async Task<T> ReadAsync<T>(TechnicalProfile profile, Func<Session, Task<T>> inspect, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(profile.TimeoutSeconds, 1, 60)));
        await using var connection = create(profile);
        await connection.OpenAsync(timeout.Token);
        return await inspect(new Session(connection, profile.TimeoutSeconds, timeout.Token));
    }

    public sealed class Session(DbConnection connection, int timeout, CancellationToken token)
    {
        public async Task<IReadOnlyList<string[]>> Rows(string statement, params (string Name, string Value)[] parameters)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = statement;
            command.CommandTimeout = Math.Clamp(timeout, 1, 60);
            foreach (var (name, value) in parameters)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.DbType = DbType.String;
                parameter.Value = value;
                command.Parameters.Add(parameter);
            }
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token);
            var rows = new List<string[]>();
            var buffer = new char[TechnicalEvidence.MaxDefinition + 1];
            var characters = 0;
            while (await reader.ReadAsync(token))
            {
                if (rows.Count == 2000) throw new InvalidDataException("Catalog row limit exceeded. Narrow the approved scope.");
                var row = new string[reader.FieldCount];
                for (var i = 0; i < row.Length; i++)
                {
                    if (await reader.IsDBNullAsync(i, token))
                    {
                        row[i] = "";
                        continue;
                    }
                    if (reader.GetFieldType(i) == typeof(string))
                    {
                        using var text = reader.GetTextReader(i);
                        var length = await text.ReadBlockAsync(buffer.AsMemory(), token);
                        if (length > TechnicalEvidence.MaxDefinition) throw new InvalidDataException("Catalog field size exceeded.");
                        row[i] = new string(buffer, 0, length);
                    }
                    else
                    {
                        row[i] = Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "";
                    }
                    characters += row[i].Length;
                    if (characters > 1024 * 1024) throw new InvalidDataException("Catalog response size exceeded.");
                }
                rows.Add(row);
            }
            return rows;
        }
    }
}
