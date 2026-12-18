using MySqlConnector;
using Serve100.Game;
using System.Text;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // Bounded to 64 statements / 1 MiB of parameter payload per wire batch.
    // A larger individual row travels alone. The caller owns the transaction,
    // rollback and COMMIT uncertainty; batching never introduces a new writer.
    private sealed class LocalWriteBatch(MySqlConnection connection, MySqlTransaction transaction) : IDisposable
    {
        private static readonly Regex ParameterToken = new("@[a-zA-Z][a-zA-Z0-9_]*", RegexOptions.CultureInvariant);
        private readonly MySqlCommand _command = new("", connection, transaction);
        private readonly StringBuilder _sql = new();
        private int _statements;
        private long _bytes;

        public async Task AddAsync(MySqlCommand command, CancellationToken token, int expectedRows=1)
        {
            long bytes = command.CommandText.Length * 2L;
            foreach (MySqlParameter parameter in command.Parameters)
                bytes += parameter.Value switch { byte[] data => data.Length, string value => value.Length * 2L, _ => 16 };
            if (_statements != 0 && (_statements >= 64 || _bytes + bytes > 1024 * 1024))
                await FlushAsync(token);
            var names = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (MySqlParameter parameter in command.Parameters)
            {
                string name = $"@b{_statements}_{names.Count}";
                names.Add(parameter.ParameterName, name);
                _command.Parameters.Add(new MySqlParameter(name, parameter.MySqlDbType)
                {
                    Value = parameter.Value,
                    Size = parameter.Size
                });
            }
            // All statements are fixed internal DML. Values remain bound and
            // every token receives a distinct parameter name in this chunk.
            _sql.Append(ParameterToken.Replace(command.CommandText, match => names[match.Value]));
            _sql.Append(";SELECT ROW_COUNT()");
            if (expectedRows != 1) _sql.Append('=').Append(expectedRows);
            _sql.Append(';');
            _statements++;
            _bytes += bytes;
        }

        public async Task FlushAsync(CancellationToken token)
        {
            if (_statements == 0) return;
            // Checking only the aggregate could hide a missed fence behind a
            // different statement affecting multiple rows.
            int counts = 0;
            // One multi-statement query provides wire batching on MySQL as
            // well as MariaDB. MySqlBatch does not guarantee this on MySQL,
            // and its command RecordsAffected is constant zero in 2.6.2.
            _command.CommandText = _sql.ToString();
            await using (var reader = await _command.ExecuteReaderAsync(token))
            {
                do
                {
                    if (reader.FieldCount == 0) continue;
                    if (reader.FieldCount != 1 || !await reader.ReadAsync(token) || reader.GetInt64(0) != 1 ||
                        await reader.ReadAsync(token)) throw new LocalEntryLeaseException();
                    counts++;
                } while (await reader.NextResultAsync(token));
            }
            if (counts != _statements) throw new LocalEntryLeaseException();
            _command.Parameters.Clear();
            _sql.Clear();
            _statements = 0;
            _bytes = 0;
        }

        public void Dispose() => _command.Dispose();
    }
}
