using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

namespace SqliteHelper
{
    public sealed class SqliteColumnInfo
    {
        public string Name { get; internal set; }
        public string Type { get; internal set; }
        public bool IsPrimaryKey { get; internal set; }
    }

    /// <summary>
    /// Full Read/Write SQLite 3 session backed by Windows' built-in winsqlite3.dll (Any CPU, zero external DLLs).
    /// </summary>
    public sealed class SqliteSession : IDisposable
    {
        private const int SQLITE_OK = 0;
        private const int SQLITE_ROW = 100;
        private const int SQLITE_DONE = 101;
        private const int SQLITE_OPEN_READWRITE = 0x00000002;
        private const int SQLITE_OPEN_CREATE = 0x00000004;

        private const int SQLITE_INTEGER = 1;
        private const int SQLITE_FLOAT = 2;
        private const int SQLITE_TEXT = 3;
        private const int SQLITE_BLOB = 4;
        private const int SQLITE_NULL = 5;

        private const uint SQLITE_DESERIALIZE_FREEONCLOSE = 1;
        private const uint SQLITE_DESERIALIZE_RESIZEABLE = 2;

        private static readonly IntPtr SQLITE_TRANSIENT = new IntPtr(-1);

        private IntPtr _db;
        private string _filePath;
        private bool _ownsTempFile;
        private bool _disposed;

        private SqliteSession(IntPtr db, string filePath, bool ownsTempFile)
        {
            _db = db;
            _filePath = filePath;
            _ownsTempFile = ownsTempFile;
        }

        public static string EngineVersion
        {
            get { return PtrToUtf8(sqlite3_libversion()) ?? "unknown"; }
        }

        public static SqliteSession Open(MemoryStream databaseStream)
        {
            if (databaseStream == null)
                throw new ArgumentNullException("databaseStream");

            return Open(databaseStream.ToArray());
        }

        public static SqliteSession Open(byte[] databaseBytes)
        {
            if (databaseBytes == null || !SqliteDatabase.IsSqlite(databaseBytes))
                throw new InvalidDataException("Buffer is not a valid SQLite 3 database.");

            IntPtr memPathPtr = AllocUtf8(":memory:");
            IntPtr db;
            int rc;
            try
            {
                rc = sqlite3_open_v2(memPathPtr, out db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, IntPtr.Zero);
            }
            finally
            {
                Marshal.FreeHGlobal(memPathPtr);
            }

            if (rc != SQLITE_OK || db == IntPtr.Zero)
            {
                string msg = db != IntPtr.Zero ? GetErrMsg(db) : ("SQLite open error code " + rc);
                if (db != IntPtr.Zero) sqlite3_close_v2(db);
                throw new InvalidDataException(msg);
            }

            IntPtr nativeBuf = sqlite3_malloc64((ulong)databaseBytes.Length);
            if (nativeBuf == IntPtr.Zero)
            {
                sqlite3_close_v2(db);
                throw new OutOfMemoryException("Failed to allocate native SQLite buffer.");
            }

            Marshal.Copy(databaseBytes, 0, nativeBuf, databaseBytes.Length);

            IntPtr schemaPtr = AllocUtf8("main");
            try
            {
                rc = sqlite3_deserialize(
                    db,
                    schemaPtr,
                    nativeBuf,
                    databaseBytes.Length,
                    databaseBytes.Length,
                    SQLITE_DESERIALIZE_FREEONCLOSE | SQLITE_DESERIALIZE_RESIZEABLE);
            }
            finally
            {
                Marshal.FreeHGlobal(schemaPtr);
            }

            if (rc != SQLITE_OK)
            {
                string msg = GetErrMsg(db);
                sqlite3_close_v2(db);
                throw new InvalidDataException("SQLite deserialize failed: " + msg);
            }

            return new SqliteSession(db, filePath: null, ownsTempFile: false);
        }

        public static SqliteSession OpenFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentNullException("filePath");
            return OpenFileInternal(filePath, ownsTempFile: false);
        }

        private static SqliteSession OpenFileInternal(string filePath, bool ownsTempFile)
        {
            IntPtr pathPtr = AllocUtf8(filePath);
            IntPtr db;
            int rc;
            try
            {
                rc = sqlite3_open_v2(pathPtr, out db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, IntPtr.Zero);
            }
            finally
            {
                Marshal.FreeHGlobal(pathPtr);
            }

            if (rc != SQLITE_OK || db == IntPtr.Zero)
            {
                string msg = db != IntPtr.Zero ? GetErrMsg(db) : ("SQLite open error code " + rc);
                if (db != IntPtr.Zero) sqlite3_close_v2(db);
                throw new InvalidDataException(msg);
            }

            var session = new SqliteSession(db, filePath, ownsTempFile);
            // Force single-file mode so ExportBytes() captures 100% of changes without external journal/WAL files
            session.Execute("PRAGMA journal_mode=DELETE;");
            session.Execute("PRAGMA synchronous=NORMAL;");
            return session;
        }

        public List<string> GetTableNames()
        {
            var rows = Query("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;");
            var list = new List<string>(rows.Count);
            foreach (var r in rows)
            {
                object v;
                if (r.TryGetValue("name", out v) && v != null)
                    list.Add(v.ToString());
            }
            return list;
        }

        public List<SqliteColumnInfo> GetColumns(string tableName)
        {
            var rows = Query("PRAGMA table_info(\"" + EscapeIdent(tableName) + "\");");
            var cols = new List<SqliteColumnInfo>(rows.Count);
            foreach (var r in rows)
            {
                cols.Add(new SqliteColumnInfo
                {
                    Name = Convert.ToString(r["name"], CultureInfo.InvariantCulture),
                    Type = Convert.ToString(r["type"], CultureInfo.InvariantCulture) ?? string.Empty,
                    IsPrimaryKey = Convert.ToInt32(r["pk"] ?? 0, CultureInfo.InvariantCulture) > 0
                });
            }
            return cols;
        }

        public long CountRows(string tableName)
        {
            var rows = Query("SELECT COUNT(*) AS cnt FROM \"" + EscapeIdent(tableName) + "\";");
            if (rows.Count == 0)
                return 0;
            return Convert.ToInt64(rows[0]["cnt"] ?? 0, CultureInfo.InvariantCulture);
        }

        public List<Dictionary<string, object>> Query(string sql, params object[] parameters)
        {
            EnsureOpen();
            IntPtr stmt = Prepare(sql, parameters);
            try
            {
                int colCount = sqlite3_column_count(stmt);
                var colNames = new string[colCount];
                for (int i = 0; i < colCount; i++)
                    colNames[i] = PtrToUtf8(sqlite3_column_name(stmt, i)) ?? ("col_" + i);

                var results = new List<Dictionary<string, object>>();
                while (true)
                {
                    int rc = sqlite3_step(stmt);
                    if (rc == SQLITE_ROW)
                    {
                        var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                        for (int i = 0; i < colCount; i++)
                            row[colNames[i]] = ReadColumnValue(stmt, i);
                        results.Add(row);
                    }
                    else if (rc == SQLITE_DONE)
                    {
                        break;
                    }
                    else
                    {
                        throw new InvalidOperationException("SQLite query failed: " + GetErrMsg(_db));
                    }
                }
                return results;
            }
            finally
            {
                sqlite3_finalize(stmt);
            }
        }

        public int Execute(string sql, params object[] parameters)
        {
            EnsureOpen();
            IntPtr stmt = Prepare(sql, parameters);
            try
            {
                int rc = sqlite3_step(stmt);
                if (rc != SQLITE_DONE && rc != SQLITE_ROW)
                    throw new InvalidOperationException("SQLite execute failed: " + GetErrMsg(_db));
                return sqlite3_changes(_db);
            }
            finally
            {
                sqlite3_finalize(stmt);
            }
        }

        public string IntegrityCheck()
        {
            var rows = Query("PRAGMA integrity_check;");
            if (rows.Count == 0)
                return "error";
            foreach (var kv in rows[0])
                return Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? "error";
            return "error";
        }

        public MemoryStream ExportToStream()
        {
            byte[] bytes = ExportBytes();
            return new MemoryStream(bytes, writable: false);
        }

        public MemoryStream ExportToStreamAndClose()
        {
            byte[] bytes = ExportBytesAndClose();
            return new MemoryStream(bytes, writable: false);
        }

        public byte[] ExportBytes()
        {
            EnsureOpen();
            if (string.IsNullOrEmpty(_filePath))
                return SerializeInMemory();

            sqlite3_close_v2(_db);
            _db = IntPtr.Zero;

            byte[] bytes = File.ReadAllBytes(_filePath);

            // Reopen if caller keeps using this session before Dispose()
            IntPtr pathPtr = AllocUtf8(_filePath);
            try
            {
                int rc = sqlite3_open_v2(pathPtr, out _db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, IntPtr.Zero);
                if (rc != SQLITE_OK)
                    throw new InvalidOperationException("Failed to reopen SQLite session after export.");
            }
            finally
            {
                Marshal.FreeHGlobal(pathPtr);
            }

            return bytes;
        }

        public byte[] ExportBytesAndClose()
        {
            EnsureOpen();
            if (string.IsNullOrEmpty(_filePath))
            {
                byte[] memBytes = SerializeInMemory();
                Dispose();
                return memBytes;
            }

            sqlite3_close_v2(_db);
            _db = IntPtr.Zero;
            byte[] bytes = File.ReadAllBytes(_filePath);
            Dispose();
            return bytes;
        }

        private byte[] SerializeInMemory()
        {
            IntPtr schemaPtr = AllocUtf8("main");
            IntPtr serializedPtr = IntPtr.Zero;
            try
            {
                long size;
                serializedPtr = sqlite3_serialize(_db, schemaPtr, out size, 0);
                if (serializedPtr == IntPtr.Zero || size <= 0)
                    throw new InvalidDataException("SQLite serialize failed: " + GetErrMsg(_db));

                byte[] result = new byte[size];
                Marshal.Copy(serializedPtr, result, 0, (int)size);
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(schemaPtr);
                if (serializedPtr != IntPtr.Zero)
                    sqlite3_free(serializedPtr);
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            if (_db != IntPtr.Zero)
            {
                try { sqlite3_close_v2(_db); } catch { }
                _db = IntPtr.Zero;
            }

            if (_ownsTempFile && !string.IsNullOrEmpty(_filePath))
            {
                try { if (File.Exists(_filePath)) File.Delete(_filePath); } catch { }
            }
        }

        private void EnsureOpen()
        {
            if (_disposed || _db == IntPtr.Zero)
                throw new ObjectDisposedException("SqliteSession");
        }

        private IntPtr Prepare(string sql, object[] parameters)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(sql ?? string.Empty);
            IntPtr sqlPtr = Marshal.AllocHGlobal(utf8.Length + 1);
            Marshal.Copy(utf8, 0, sqlPtr, utf8.Length);
            Marshal.WriteByte(sqlPtr, utf8.Length, 0);

            IntPtr stmt;
            try
            {
                int rc = sqlite3_prepare_v2(_db, sqlPtr, utf8.Length, out stmt, IntPtr.Zero);
                if (rc != SQLITE_OK || stmt == IntPtr.Zero)
                    throw new InvalidOperationException("SQLite prepare failed: " + GetErrMsg(_db) + " (SQL: " + sql + ")");
            }
            finally
            {
                Marshal.FreeHGlobal(sqlPtr);
            }

            if (parameters != null)
            {
                for (int i = 0; i < parameters.Length; i++)
                {
                    int idx = i + 1;
                    BindParameter(stmt, idx, parameters[i]);
                }
            }

            return stmt;
        }

        private void BindParameter(IntPtr stmt, int index, object value)
        {
            int rc;
            if (value == null || value is DBNull)
            {
                rc = sqlite3_bind_null(stmt, index);
            }
            else if (value is bool b)
            {
                rc = sqlite3_bind_int64(stmt, index, b ? 1L : 0L);
            }
            else if (value is byte || value is sbyte || value is short || value is ushort || value is int || value is uint || value is long)
            {
                rc = sqlite3_bind_int64(stmt, index, Convert.ToInt64(value, CultureInfo.InvariantCulture));
            }
            else if (value is ulong u64)
            {
                rc = sqlite3_bind_int64(stmt, index, unchecked((long)u64));
            }
            else if (value is float || value is double || value is decimal)
            {
                rc = sqlite3_bind_double(stmt, index, Convert.ToDouble(value, CultureInfo.InvariantCulture));
            }
            else if (value is byte[] blob)
            {
                if (blob.Length == 0)
                {
                    rc = sqlite3_bind_blob(stmt, index, IntPtr.Zero, 0, SQLITE_TRANSIENT);
                }
                else
                {
                    IntPtr ptr = Marshal.AllocHGlobal(blob.Length);
                    try
                    {
                        Marshal.Copy(blob, 0, ptr, blob.Length);
                        rc = sqlite3_bind_blob(stmt, index, ptr, blob.Length, SQLITE_TRANSIENT);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(ptr);
                    }
                }
            }
            else
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                if (utf8.Length == 0)
                {
                    IntPtr emptyPtr = Marshal.AllocHGlobal(1);
                    Marshal.WriteByte(emptyPtr, 0, 0);
                    try { rc = sqlite3_bind_text(stmt, index, emptyPtr, 0, SQLITE_TRANSIENT); }
                    finally { Marshal.FreeHGlobal(emptyPtr); }
                }
                else
                {
                    IntPtr ptr = Marshal.AllocHGlobal(utf8.Length);
                    try
                    {
                        Marshal.Copy(utf8, 0, ptr, utf8.Length);
                        rc = sqlite3_bind_text(stmt, index, ptr, utf8.Length, SQLITE_TRANSIENT);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(ptr);
                    }
                }
            }

            if (rc != SQLITE_OK)
                throw new InvalidOperationException("SQLite bind parameter #" + index + " failed: " + GetErrMsg(_db));
        }

        private static object ReadColumnValue(IntPtr stmt, int colIndex)
        {
            int type = sqlite3_column_type(stmt, colIndex);
            switch (type)
            {
                case SQLITE_NULL:
                    return null;
                case SQLITE_INTEGER:
                    return sqlite3_column_int64(stmt, colIndex);
                case SQLITE_FLOAT:
                    return sqlite3_column_double(stmt, colIndex);
                case SQLITE_TEXT:
                {
                    int len = sqlite3_column_bytes(stmt, colIndex);
                    if (len <= 0) return string.Empty;
                    IntPtr ptr = sqlite3_column_text(stmt, colIndex);
                    if (ptr == IntPtr.Zero) return string.Empty;
                    byte[] buf = new byte[len];
                    Marshal.Copy(ptr, buf, 0, len);
                    return Encoding.UTF8.GetString(buf);
                }
                case SQLITE_BLOB:
                {
                    int len = sqlite3_column_bytes(stmt, colIndex);
                    if (len <= 0) return new byte[0];
                    IntPtr ptr = sqlite3_column_blob(stmt, colIndex);
                    if (ptr == IntPtr.Zero) return new byte[0];
                    byte[] buf = new byte[len];
                    Marshal.Copy(ptr, buf, 0, len);
                    return buf;
                }
                default:
                    return null;
            }
        }

        private static string GetErrMsg(IntPtr db)
        {
            return PtrToUtf8(sqlite3_errmsg(db)) ?? "Unknown SQLite error";
        }

        internal static string EscapeIdent(string identifier)
        {
            return (identifier ?? string.Empty).Replace("\"", "\"\"");
        }

        private static IntPtr AllocUtf8(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
            IntPtr ptr = Marshal.AllocHGlobal(bytes.Length + 1);
            if (bytes.Length > 0)
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
            Marshal.WriteByte(ptr, bytes.Length, 0);
            return ptr;
        }

        private static string PtrToUtf8(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero)
                return null;
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0)
                len++;
            if (len == 0)
                return string.Empty;
            byte[] buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern IntPtr sqlite3_libversion();

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_open_v2(IntPtr filename, out IntPtr ppDb, int flags, IntPtr zVfs);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_close_v2(IntPtr db);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern IntPtr sqlite3_errmsg(IntPtr db);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_prepare_v2(IntPtr db, IntPtr zSql, int nByte, out IntPtr ppStmt, IntPtr pzTail);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_step(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_finalize(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_changes(IntPtr db);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_column_count(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern IntPtr sqlite3_column_name(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_column_type(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_column_bytes(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern long sqlite3_column_int64(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern double sqlite3_column_double(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern IntPtr sqlite3_column_text(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_bind_null(IntPtr stmt, int idx);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_bind_int64(IntPtr stmt, int idx, long val);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_bind_double(IntPtr stmt, int idx, double val);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_bind_text(IntPtr stmt, int idx, IntPtr text, int n, IntPtr freeProc);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_bind_blob(IntPtr stmt, int idx, IntPtr data, int n, IntPtr freeProc);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern IntPtr sqlite3_malloc64(ulong n);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern void sqlite3_free(IntPtr ptr);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern int sqlite3_deserialize(IntPtr db, IntPtr zSchema, IntPtr pData, long szDb, long szBuf, uint mFlags);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern IntPtr sqlite3_serialize(IntPtr db, IntPtr zSchema, out long piSize, uint mFlags);
    }

    public static class SqliteJsonEditor
    {
        private const string BlobPrefix = "base64:";

        public static string ExportToEditableJson(MemoryStream dbStream, int maxRowsPerTable = 100)
        {
            using (var session = SqliteSession.Open(dbStream))
                return ExportToEditableJson(session, maxRowsPerTable);
        }

        public static string ExportToEditableJson(byte[] dbBytes, int maxRowsPerTable = 100)
        {
            using (var session = SqliteSession.Open(dbBytes))
                return ExportToEditableJson(session, maxRowsPerTable);
        }

        private static string ExportToEditableJson(SqliteSession session, int maxRowsPerTable)
        {
            List<string> tableNames = session.GetTableNames();
            var tablesDict = new Dictionary<string, object>();

            foreach (string tableName in tableNames)
            {
                string safeName = SqliteSession.EscapeIdent(tableName);
                long totalRows = session.CountRows(tableName);
                List<SqliteColumnInfo> cols = session.GetColumns(tableName);

                var rawRows = session.Query(
                    "SELECT rowid AS _rowid, * FROM \"" + safeName + "\" LIMIT " + maxRowsPerTable + ";");

                var jsonRows = new List<Dictionary<string, object>>(rawRows.Count);
                foreach (var r in rawRows)
                {
                    var rowObj = new Dictionary<string, object>();
                    foreach (var kv in r)
                        rowObj[kv.Key] = ToJsonValue(kv.Value);
                    jsonRows.Add(rowObj);
                }

                var colNames = new List<string>(cols.Count);
                foreach (var c in cols)
                    colNames.Add(c.Name);

                tablesDict[tableName] = new Dictionary<string, object>
                {
                    { "_totalRows", totalRows },
                    { "_truncated", totalRows > maxRowsPerTable },
                    { "columns", colNames },
                    { "rows", jsonRows }
                };
            }

            var root = new Dictionary<string, object>
            {
                {
                    "_sqlite", new Dictionary<string, object>
                    {
                        { "engineVersion", SqliteSession.EngineVersion },
                        { "tableCount", tableNames.Count },
                        { "maxRowsPerTable", maxRowsPerTable },
                        { "hint", "Edit values in tables.*.rows (keep _rowid) or add SQL statements into _sql array." }
                    }
                },
                { "_sql", new List<string>() },
                { "tables", tablesDict }
            };

            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            return PrettyPrintJson(serializer.Serialize(root));
        }

        public static MemoryStream ApplyEditableJsonToStream(MemoryStream originalDbStream, string editedJson)
        {
            if (originalDbStream == null) throw new ArgumentNullException("originalDbStream");
            if (string.IsNullOrWhiteSpace(editedJson)) throw new InvalidDataException("Edited JSON is empty.");

            using (var session = SqliteSession.Open(originalDbStream))
            {
                ApplyJsonToSession(session, editedJson);
                return session.ExportToStreamAndClose();
            }
        }

        public static byte[] ApplyEditableJson(byte[] originalDbBytes, string editedJson)
        {
            if (originalDbBytes == null) throw new ArgumentNullException("originalDbBytes");
            if (string.IsNullOrWhiteSpace(editedJson)) throw new InvalidDataException("Edited JSON is empty.");

            using (var session = SqliteSession.Open(originalDbBytes))
            {
                ApplyJsonToSession(session, editedJson);
                return session.ExportBytesAndClose();
            }
        }

        private static void ApplyJsonToSession(SqliteSession session, string editedJson)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = serializer.Deserialize<Dictionary<string, object>>(editedJson);
            if (root == null)
                throw new InvalidDataException("Invalid SQLite JSON.");

            session.Execute("BEGIN IMMEDIATE;");
            try
            {
                object tablesObj;
                if (root.TryGetValue("tables", out tablesObj) && tablesObj is Dictionary<string, object> tablesDict)
                {
                    foreach (var tableEntry in tablesDict)
                    {
                        string tableName = tableEntry.Key;
                        var tableData = tableEntry.Value as Dictionary<string, object>;
                        if (tableData == null)
                            continue;

                        object rowsObj;
                        if (!tableData.TryGetValue("rows", out rowsObj))
                            continue;

                        var rowsList = rowsObj as System.Collections.IEnumerable;
                        if (rowsList == null)
                            continue;

                        ApplyTableRows(session, tableName, rowsList);
                    }
                }

                object sqlListObj;
                if (root.TryGetValue("_sql", out sqlListObj) && sqlListObj is System.Collections.IEnumerable sqlList)
                {
                    foreach (object item in sqlList)
                    {
                        string sql = Convert.ToString(item, CultureInfo.InvariantCulture);
                        if (!string.IsNullOrWhiteSpace(sql))
                            session.Execute(sql);
                    }
                }

                session.Execute("COMMIT;");
            }
            catch
            {
                try { session.Execute("ROLLBACK;"); } catch { }
                throw;
            }

            string integrity = session.IntegrityCheck();
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SQLite integrity check failed: " + integrity);
        }

        private static void ApplyTableRows(SqliteSession session, string tableName, System.Collections.IEnumerable rowsList)
        {
            string safeTable = SqliteSession.EscapeIdent(tableName);
            List<SqliteColumnInfo> schemaCols = session.GetColumns(tableName);
            var validCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in schemaCols)
                validCols.Add(c.Name);

            foreach (object rawRowObj in rowsList)
            {
                var rowDict = rawRowObj as Dictionary<string, object>;
                if (rowDict == null)
                    continue;

                object rowIdObj;
                if (rowDict.TryGetValue("_rowid", out rowIdObj) && rowIdObj != null)
                {
                    long rowId = Convert.ToInt64(rowIdObj, CultureInfo.InvariantCulture);
                    var existing = session.Query("SELECT * FROM \"" + safeTable + "\" WHERE rowid = ?;", rowId);
                    if (existing.Count == 0)
                        continue;

                    Dictionary<string, object> origRow = existing[0];
                    var setClauses = new List<string>();
                    var paramValues = new List<object>();

                    foreach (var kv in rowDict)
                    {
                        if (string.Equals(kv.Key, "_rowid", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (!validCols.Contains(kv.Key))
                            continue;

                        object origVal;
                        origRow.TryGetValue(kv.Key, out origVal);
                        object newVal = FromJsonValue(kv.Value, origVal);

                        if (!ValuesEqual(origVal, newVal))
                        {
                            setClauses.Add("\"" + SqliteSession.EscapeIdent(kv.Key) + "\" = ?");
                            paramValues.Add(newVal);
                        }
                    }

                    if (setClauses.Count > 0)
                    {
                        paramValues.Add(rowId);
                        string updateSql = "UPDATE \"" + safeTable + "\" SET " + string.Join(", ", setClauses) + " WHERE rowid = ?;";
                        session.Execute(updateSql, paramValues.ToArray());
                    }
                }
                else
                {
                    var insertCols = new List<string>();
                    var insertVals = new List<object>();
                    var placeholders = new List<string>();

                    foreach (var kv in rowDict)
                    {
                        if (string.Equals(kv.Key, "_rowid", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (!validCols.Contains(kv.Key))
                            continue;

                        insertCols.Add("\"" + SqliteSession.EscapeIdent(kv.Key) + "\"");
                        insertVals.Add(FromJsonValue(kv.Value, null));
                        placeholders.Add("?");
                    }

                    if (insertCols.Count > 0)
                    {
                        string insertSql = "INSERT INTO \"" + safeTable + "\" (" + string.Join(", ", insertCols) + ") VALUES (" + string.Join(", ", placeholders) + ");";
                        session.Execute(insertSql, insertVals.ToArray());
                    }
                }
            }
        }

        private static object ToJsonValue(object val)
        {
            if (val == null)
                return null;
            if (val is byte[] bytes)
                return BlobPrefix + Convert.ToBase64String(bytes);
            if (val is double d && (double.IsNaN(d) || double.IsInfinity(d)))
                return d.ToString("R", CultureInfo.InvariantCulture);
            return val;
        }

        private static object FromJsonValue(object jsonVal, object originalHint)
        {
            if (jsonVal == null)
                return null;

            if (jsonVal is string s && s.StartsWith(BlobPrefix, StringComparison.Ordinal))
                return Convert.FromBase64String(s.Substring(BlobPrefix.Length));

            if (originalHint is double && (jsonVal is int || jsonVal is long || jsonVal is decimal))
                return Convert.ToDouble(jsonVal, CultureInfo.InvariantCulture);

            return jsonVal;
        }

        private static bool ValuesEqual(object a, object b)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null) return false;
            if (a is byte[] ba && b is byte[] bb)
            {
                if (ba.Length != bb.Length) return false;
                for (int i = 0; i < ba.Length; i++)
                {
                    if (ba[i] != bb[i]) return false;
                }
                return true;
            }
            if ((a is long || a is int) && (b is long || b is int))
                return Convert.ToInt64(a, CultureInfo.InvariantCulture) == Convert.ToInt64(b, CultureInfo.InvariantCulture);
            if ((a is double || a is float || a is decimal) && (b is double || b is float || b is decimal))
                return Math.Abs(Convert.ToDouble(a, CultureInfo.InvariantCulture) - Convert.ToDouble(b, CultureInfo.InvariantCulture)) < 1e-12;
            return Equals(a, b);
        }

        private static string PrettyPrintJson(string compactJson)
        {
            var sb = new StringBuilder(compactJson.Length * 2);
            int indent = 0;
            bool inQuotes = false;
            bool escaped = false;

            for (int i = 0; i < compactJson.Length; i++)
            {
                char ch = compactJson[i];
                if (escaped) { sb.Append(ch); escaped = false; continue; }
                if (ch == '\\' && inQuotes) { sb.Append(ch); escaped = true; continue; }
                if (ch == '"') { inQuotes = !inQuotes; sb.Append(ch); continue; }
                if (inQuotes) { sb.Append(ch); continue; }

                if (ch == '{' || ch == '[')
                {
                    char next = PeekNextNonWs(compactJson, i + 1);
                    if ((ch == '{' && next == '}') || (ch == '[' && next == ']'))
                    {
                        sb.Append(ch).Append(next);
                        i = compactJson.IndexOf(next, i + 1);
                        continue;
                    }
                    sb.Append(ch);
                    sb.AppendLine();
                    indent++;
                    sb.Append(' ', indent * 2);
                }
                else if (ch == '}' || ch == ']')
                {
                    sb.AppendLine();
                    indent = Math.Max(0, indent - 1);
                    sb.Append(' ', indent * 2);
                    sb.Append(ch);
                }
                else if (ch == ',')
                {
                    sb.Append(ch);
                    sb.AppendLine();
                    sb.Append(' ', indent * 2);
                }
                else if (ch == ':')
                {
                    sb.Append(": ");
                }
                else if (!char.IsWhiteSpace(ch))
                {
                    sb.Append(ch);
                }
            }

            return sb.ToString();
        }

        private static char PeekNextNonWs(string s, int start)
        {
            for (int i = start; i < s.Length; i++)
            {
                if (!char.IsWhiteSpace(s[i]))
                    return s[i];
            }
            return '\0';
        }
    }
}
