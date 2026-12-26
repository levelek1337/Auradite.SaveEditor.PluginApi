using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Auradite.PluginApi;

namespace SqliteHelper
{
    /// <summary>
    /// Global pure-managed SQLite 3 reader helper (no native sqlite3.dll required, works on AnyCPU).
    /// </summary>
    public sealed class SqliteHelperFacade : ISaveHelper
    {
        public static readonly SqliteHelperFacade Instance = new SqliteHelperFacade();

        public Guid HelperId { get { return SqliteHelperId; } }
        public string Name { get { return "SqliteHelper"; } }
        public string Version { get { return "1.0.0"; } }

        public bool IsSqlite(byte[] data)
        {
            return SqliteDatabase.IsSqlite(data);
        }

        public SqliteDatabase Open(byte[] data)
        {
            return SqliteDatabase.Open(data);
        }

        public SqliteDatabase OpenFile(string path)
        {
            return SqliteDatabase.OpenFile(path);
        }

        public SqliteSession OpenReadWrite(byte[] data)
        {
            return SqliteSession.Open(data);
        }

        public SqliteSession OpenReadWrite(MemoryStream dataStream)
        {
            return SqliteSession.Open(dataStream);
        }

        public SqliteSession OpenFileReadWrite(string path)
        {
            return SqliteSession.OpenFile(path);
        }

        public string ExportToEditableJson(byte[] dbBytes, int maxRowsPerTable = 100)
        {
            return SqliteJsonEditor.ExportToEditableJson(dbBytes, maxRowsPerTable);
        }

        public string ExportToEditableJson(MemoryStream dbStream, int maxRowsPerTable = 100)
        {
            return SqliteJsonEditor.ExportToEditableJson(dbStream, maxRowsPerTable);
        }

        public byte[] ApplyEditableJson(byte[] originalDbBytes, string editedJson)
        {
            return SqliteJsonEditor.ApplyEditableJson(originalDbBytes, editedJson);
        }

        public MemoryStream ApplyEditableJsonToStream(MemoryStream originalDbStream, string editedJson)
        {
            return SqliteJsonEditor.ApplyEditableJsonToStream(originalDbStream, editedJson);
        }
    }

    public sealed class SqliteTableInfo
    {
        public string Name { get; internal set; }
        public int RootPage { get; internal set; }
        public string Sql { get; internal set; }
        public IReadOnlyList<string> ColumnNames { get; internal set; }
        public int IntegerPrimaryKeyIndex { get; internal set; }
    }

    public sealed class SqliteRow
    {
        public long RowId { get; internal set; }
        public Dictionary<string, object> Values { get; internal set; }
    }

    /// <summary>
    /// Lightweight read-only pure C# SQLite 3 database reader operating directly on byte[].
    /// </summary>
    public sealed class SqliteDatabase
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("SQLite format 3\0");

        private readonly byte[] _data;
        private readonly int _pageSize;
        private readonly int _usableSize;
        private readonly int _pageCount;
        private readonly Encoding _textEncoding;
        private readonly List<SqliteTableInfo> _tables;

        public int PageSize { get { return _pageSize; } }
        public int PageCount { get { return _pageCount; } }
        public IReadOnlyList<SqliteTableInfo> Tables { get { return _tables; } }

        private SqliteDatabase(byte[] data, int pageSize, int usableSize, int pageCount, Encoding textEncoding)
        {
            _data = data;
            _pageSize = pageSize;
            _usableSize = usableSize;
            _pageCount = pageCount;
            _textEncoding = textEncoding;
            _tables = ReadSchema();
        }

        public static bool IsSqlite(byte[] data)
        {
            if (data == null || data.Length < 100)
                return false;
            for (int i = 0; i < Magic.Length; i++)
            {
                if (data[i] != Magic[i])
                    return false;
            }
            return true;
        }

        public static SqliteDatabase OpenFile(string path)
        {
            return Open(File.ReadAllBytes(path));
        }

        public static SqliteDatabase Open(byte[] data)
        {
            if (!IsSqlite(data))
                throw new InvalidDataException("Buffer is not a valid SQLite 3 database.");

            int pageSize = (data[16] << 8) | data[17];
            if (pageSize == 1)
                pageSize = 65536;
            if (pageSize < 512 || pageSize > 65536 || (pageSize & (pageSize - 1)) != 0)
                throw new InvalidDataException("Invalid SQLite page size: " + pageSize + ".");

            int reserved = data[20];
            int usableSize = pageSize - reserved;
            if (usableSize < 480)
                throw new InvalidDataException("Invalid SQLite usable page size.");

            int pageCount = data.Length / pageSize;
            uint encCode = ReadUInt32BE(data, 56);
            Encoding textEnc;
            if (encCode == 2) textEnc = Encoding.Unicode;
            else if (encCode == 3) textEnc = Encoding.BigEndianUnicode;
            else textEnc = Encoding.UTF8;

            return new SqliteDatabase(data, pageSize, usableSize, pageCount, textEnc);
        }

        public SqliteTableInfo FindTable(string tableName)
        {
            foreach (var t in _tables)
            {
                if (string.Equals(t.Name, tableName, StringComparison.OrdinalIgnoreCase))
                    return t;
            }
            return null;
        }

        public int CountRows(string tableName)
        {
            SqliteTableInfo table = FindTable(tableName);
            if (table == null)
                throw new KeyNotFoundException("Table not found: " + tableName);
            return CountTableLeafCells(table.RootPage, new HashSet<int>());
        }

        public List<SqliteRow> ReadTableRows(string tableName, int maxRows = 500)
        {
            SqliteTableInfo table = FindTable(tableName);
            if (table == null)
                throw new KeyNotFoundException("Table not found: " + tableName);

            var rawRows = new List<RawRecord>();
            ReadBTreeTable(table.RootPage, rawRows, maxRows, new HashSet<int>());

            var result = new List<SqliteRow>(rawRows.Count);
            foreach (var rec in rawRows)
            {
                var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < rec.Fields.Count; i++)
                {
                    string colName = (i < table.ColumnNames.Count) ? table.ColumnNames[i] : ("col_" + i);
                    object val = rec.Fields[i];
                    if (val == null && i == table.IntegerPrimaryKeyIndex)
                        val = rec.RowId;
                    dict[colName] = val;
                }
                result.Add(new SqliteRow { RowId = rec.RowId, Values = dict });
            }
            return result;
        }

        private List<SqliteTableInfo> ReadSchema()
        {
            var rawRows = new List<RawRecord>();
            ReadBTreeTable(1, rawRows, 10000, new HashSet<int>());

            var tables = new List<SqliteTableInfo>();
            foreach (var rec in rawRows)
            {
                if (rec.Fields.Count < 5)
                    continue;
                string type = rec.Fields[0] as string;
                string name = rec.Fields[1] as string;
                if (!string.Equals(type, "table", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(name))
                    continue;

                int rootPage = Convert.ToInt32(rec.Fields[3] ?? 0);
                string sql = rec.Fields[4] as string ?? string.Empty;
                int ipkIndex;
                List<string> cols = ParseCreateTableColumns(sql, out ipkIndex);

                tables.Add(new SqliteTableInfo
                {
                    Name = name,
                    RootPage = rootPage,
                    Sql = sql,
                    ColumnNames = cols,
                    IntegerPrimaryKeyIndex = ipkIndex
                });
            }
            return tables;
        }

        private int CountTableLeafCells(int pageNumber, HashSet<int> visited)
        {
            if (pageNumber < 1 || pageNumber > _pageCount || !visited.Add(pageNumber))
                return 0;

            int pageStart = (pageNumber - 1) * _pageSize;
            int headerStart = pageNumber == 1 ? pageStart + 100 : pageStart;
            if (headerStart + 8 > _data.Length)
                return 0;

            byte pageType = _data[headerStart];
            int cellCount = ReadUInt16BE(_data, headerStart + 3);

            if (pageType == 0x0D)
                return cellCount;

            if (pageType == 0x05)
            {
                int total = 0;
                int ptrBase = headerStart + 12;
                for (int i = 0; i < cellCount; i++)
                {
                    int cellOff = pageStart + ReadUInt16BE(_data, ptrBase + i * 2);
                    int leftChild = (int)ReadUInt32BE(_data, cellOff);
                    total += CountTableLeafCells(leftChild, visited);
                }
                int rightMost = (int)ReadUInt32BE(_data, headerStart + 8);
                total += CountTableLeafCells(rightMost, visited);
                return total;
            }

            return 0;
        }

        private void ReadBTreeTable(int pageNumber, List<RawRecord> output, int maxRows, HashSet<int> visited)
        {
            if (output.Count >= maxRows || pageNumber < 1 || pageNumber > _pageCount || !visited.Add(pageNumber))
                return;

            int pageStart = (pageNumber - 1) * _pageSize;
            int headerStart = pageNumber == 1 ? pageStart + 100 : pageStart;
            if (headerStart + 8 > _data.Length)
                return;

            byte pageType = _data[headerStart];
            int cellCount = ReadUInt16BE(_data, headerStart + 3);

            if (pageType == 0x05)
            {
                int ptrBase = headerStart + 12;
                for (int i = 0; i < cellCount && output.Count < maxRows; i++)
                {
                    int cellOff = pageStart + ReadUInt16BE(_data, ptrBase + i * 2);
                    if (cellOff + 4 > _data.Length) break;
                    int leftChild = (int)ReadUInt32BE(_data, cellOff);
                    ReadBTreeTable(leftChild, output, maxRows, visited);
                }
                if (output.Count < maxRows)
                {
                    int rightMost = (int)ReadUInt32BE(_data, headerStart + 8);
                    ReadBTreeTable(rightMost, output, maxRows, visited);
                }
            }
            else if (pageType == 0x0D)
            {
                int ptrBase = headerStart + 8;
                for (int i = 0; i < cellCount && output.Count < maxRows; i++)
                {
                    int cellOff = pageStart + ReadUInt16BE(_data, ptrBase + i * 2);
                    RawRecord rec = ReadLeafCell(cellOff);
                    if (rec != null)
                        output.Add(rec);
                }
            }
        }

        private RawRecord ReadLeafCell(int offset)
        {
            if (offset < 0 || offset >= _data.Length)
                return null;

            int pos = offset;
            long payloadLen = ReadVarint(_data, ref pos);
            long rowId = ReadVarint(_data, ref pos);
            if (payloadLen <= 0 || payloadLen > 32 * 1024 * 1024)
                return null;

            int maxLocal = _usableSize - 35;
            byte[] payload;
            if (payloadLen <= maxLocal)
            {
                if (pos + payloadLen > _data.Length)
                    return null;
                payload = new byte[payloadLen];
                Buffer.BlockCopy(_data, pos, payload, 0, (int)payloadLen);
            }
            else
            {
                int minLocal = ((_usableSize - 12) * 32 / 255) - 23;
                int k = minLocal + (int)((payloadLen - minLocal) % (_usableSize - 4));
                int localLen = (k <= maxLocal) ? k : minLocal;

                payload = new byte[payloadLen];
                if (pos + localLen + 4 > _data.Length)
                    return null;
                Buffer.BlockCopy(_data, pos, payload, 0, localLen);
                int copied = localLen;
                int nextPage = (int)ReadUInt32BE(_data, pos + localLen);

                int safety = 0;
                while (copied < payloadLen && nextPage >= 1 && nextPage <= _pageCount && safety++ < 100000)
                {
                    int ovStart = (nextPage - 1) * _pageSize;
                    if (ovStart + _usableSize > _data.Length)
                        break;
                    int nextOv = (int)ReadUInt32BE(_data, ovStart);
                    int take = Math.Min((int)payloadLen - copied, _usableSize - 4);
                    Buffer.BlockCopy(_data, ovStart + 4, payload, copied, take);
                    copied += take;
                    nextPage = nextOv;
                }
            }

            return DecodeRecord(rowId, payload);
        }

        private RawRecord DecodeRecord(long rowId, byte[] payload)
        {
            int pos = 0;
            long headerSize = ReadVarint(payload, ref pos);
            if (headerSize <= 0 || headerSize > payload.Length)
                return null;

            var serialTypes = new List<long>();
            while (pos < headerSize)
                serialTypes.Add(ReadVarint(payload, ref pos));

            int bodyPos = (int)headerSize;
            var fields = new List<object>(serialTypes.Count);

            foreach (long st in serialTypes)
            {
                if (st == 0)
                {
                    fields.Add(null);
                }
                else if (st == 1)
                {
                    fields.Add((long)unchecked((sbyte)payload[bodyPos]));
                    bodyPos += 1;
                }
                else if (st == 2)
                {
                    fields.Add(ReadSignedIntBE(payload, bodyPos, 2));
                    bodyPos += 2;
                }
                else if (st == 3)
                {
                    fields.Add(ReadSignedIntBE(payload, bodyPos, 3));
                    bodyPos += 3;
                }
                else if (st == 4)
                {
                    fields.Add(ReadSignedIntBE(payload, bodyPos, 4));
                    bodyPos += 4;
                }
                else if (st == 5)
                {
                    fields.Add(ReadSignedIntBE(payload, bodyPos, 6));
                    bodyPos += 6;
                }
                else if (st == 6)
                {
                    fields.Add(ReadSignedIntBE(payload, bodyPos, 8));
                    bodyPos += 8;
                }
                else if (st == 7)
                {
                    byte[] rev = new byte[8];
                    for (int i = 0; i < 8; i++)
                        rev[7 - i] = payload[bodyPos + i];
                    fields.Add(BitConverter.ToDouble(rev, 0));
                    bodyPos += 8;
                }
                else if (st == 8)
                {
                    fields.Add(0L);
                }
                else if (st == 9)
                {
                    fields.Add(1L);
                }
                else if (st >= 12 && (st & 1) == 0)
                {
                    int len = (int)((st - 12) / 2);
                    byte[] blob = new byte[len];
                    if (len > 0 && bodyPos + len <= payload.Length)
                        Buffer.BlockCopy(payload, bodyPos, blob, 0, len);
                    fields.Add(blob);
                    bodyPos += len;
                }
                else if (st >= 13 && (st & 1) == 1)
                {
                    int len = (int)((st - 13) / 2);
                    string s = (len > 0 && bodyPos + len <= payload.Length)
                        ? _textEncoding.GetString(payload, bodyPos, len)
                        : string.Empty;
                    fields.Add(s);
                    bodyPos += len;
                }
                else
                {
                    fields.Add(null);
                }
            }

            return new RawRecord { RowId = rowId, Fields = fields };
        }

        private static List<string> ParseCreateTableColumns(string sql, out int ipkIndex)
        {
            ipkIndex = -1;
            var cols = new List<string>();
            if (string.IsNullOrWhiteSpace(sql))
                return cols;

            int open = sql.IndexOf('(');
            int close = sql.LastIndexOf(')');
            if (open < 0 || close <= open)
                return cols;

            string inner = sql.Substring(open + 1, close - open - 1);
            var parts = SplitTopLevelCommas(inner);

            foreach (string rawPart in parts)
            {
                string part = rawPart.Trim();
                if (string.IsNullOrEmpty(part))
                    continue;
                if (Regex.IsMatch(part, @"^(PRIMARY\s+KEY|UNIQUE|CHECK|FOREIGN\s+KEY|CONSTRAINT)\b", RegexOptions.IgnoreCase))
                    continue;

                string colName;
                if (part[0] == '"' || part[0] == '[' || part[0] == '`')
                {
                    char endChar = part[0] == '[' ? ']' : part[0];
                    int endIdx = part.IndexOf(endChar, 1);
                    colName = endIdx > 1 ? part.Substring(1, endIdx - 1) : part;
                }
                else
                {
                    int sp = part.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
                    colName = sp > 0 ? part.Substring(0, sp) : part;
                }

                if (Regex.IsMatch(part, @"\bINTEGER\s+PRIMARY\s+KEY\b", RegexOptions.IgnoreCase))
                    ipkIndex = cols.Count;

                cols.Add(colName);
            }

            return cols;
        }

        private static List<string> SplitTopLevelCommas(string text)
        {
            var list = new List<string>();
            int depth = 0;
            bool inSingle = false;
            bool inDouble = false;
            int start = 0;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\'' && !inDouble) inSingle = !inSingle;
                else if (ch == '"' && !inSingle) inDouble = !inDouble;
                else if (!inSingle && !inDouble)
                {
                    if (ch == '(') depth++;
                    else if (ch == ')' && depth > 0) depth--;
                    else if (ch == ',' && depth == 0)
                    {
                        list.Add(text.Substring(start, i - start));
                        start = i + 1;
                    }
                }
            }
            if (start < text.Length)
                list.Add(text.Substring(start));
            return list;
        }

        private static long ReadVarint(byte[] buf, ref int pos)
        {
            long val = 0;
            for (int i = 0; i < 8; i++)
            {
                if (pos >= buf.Length)
                    return val;
                byte b = buf[pos++];
                val = (val << 7) | (uint)(b & 0x7F);
                if ((b & 0x80) == 0)
                    return val;
            }
            if (pos < buf.Length)
                val = (val << 8) | buf[pos++];
            return val;
        }

        private static long ReadSignedIntBE(byte[] buf, int offset, int byteCount)
        {
            ulong raw = 0;
            for (int i = 0; i < byteCount; i++)
                raw = (raw << 8) | buf[offset + i];
            ulong signBit = 1UL << (byteCount * 8 - 1);
            if ((raw & signBit) != 0)
            {
                ulong mask = byteCount == 8 ? ulong.MaxValue : ((1UL << (byteCount * 8)) - 1UL);
                raw |= ~mask;
            }
            return unchecked((long)raw);
        }

        private static int ReadUInt16BE(byte[] buf, int offset)
        {
            return (buf[offset] << 8) | buf[offset + 1];
        }

        private static uint ReadUInt32BE(byte[] buf, int offset)
        {
            return ((uint)buf[offset] << 24)
                 | ((uint)buf[offset + 1] << 16)
                 | ((uint)buf[offset + 2] << 8)
                 | buf[offset + 3];
        }

        private sealed class RawRecord
        {
            public long RowId;
            public List<object> Fields;
        }
    }
}
