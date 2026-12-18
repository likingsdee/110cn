using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Serve100.LegacySqliteImport;

internal enum ImportField { Integer, Bytes, Unicode }
internal sealed record ImportColumn(string Name, ImportField Field, bool Generated = false);

internal sealed record ImportTable(string Name, ImportColumn[] Columns, int[] Keys, List<object?[]> Rows)
{
    internal int ColumnIndex(string name)
    {
        int index = Array.FindIndex(Columns, column => column.Name == name);
        return index >= 0 ? index : throw new InvalidDataException($"Mapped table {Name} lacks column {name}.");
    }

    internal void SortByKey()
    {
        Rows.Sort((left, right) =>
        {
            foreach (int index in Keys)
            {
                int comparison = Columns[index].Field == ImportField.Integer
                    ? ((long)left[index]!).CompareTo((long)right[index]!)
                    : ((byte[])left[index]!).AsSpan().SequenceCompareTo((byte[])right[index]!);
                if (comparison != 0)
                    return comparison;
            }
            return 0;
        });
    }

    internal byte[] Digest(CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Bytes(4, SourceSnapshotPlanner.StrictUtf8.GetBytes(Name));
        foreach (var column in Columns)
        {
            Bytes(5, SourceSnapshotPlanner.StrictUtf8.GetBytes(column.Name));
            hash.AppendData([(byte)column.Field, column.Generated ? (byte)1 : (byte)0]);
        }
        foreach (var row in Rows)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData([0x10]);
            foreach (object? value in row)
            {
                if (value is null) hash.AppendData([0]);
                else if (value is long number) Number(1, number);
                else Bytes(2, (byte[])value);
            }
        }
        return hash.GetHashAndReset();

        void Number(byte tag, long number)
        {
            Span<byte> frame = stackalloc byte[9];
            frame[0] = tag;
            BinaryPrimitives.WriteInt64LittleEndian(frame[1..], number);
            hash.AppendData(frame);
        }

        void Bytes(byte tag, byte[] bytes)
        {
            Number(tag, bytes.Length);
            hash.AppendData(bytes);
        }
    }

    internal static string Quote(string name) => "`" + name.Replace("`", "``", StringComparison.Ordinal) + "`";
}
