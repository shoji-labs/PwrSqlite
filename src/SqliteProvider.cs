using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Management.Automation;
using System.Management.Automation.Provider;
using System.Text;
using Microsoft.Data.Sqlite;

namespace PwrSqlite
{
    /// <summary>
    /// A PSDrive that is backed by a single SQLite database file. The open
    /// connection lives for the lifetime of the drive.
    /// </summary>
    public sealed class SqliteDriveInfo : PSDriveInfo
    {
        public SqliteDriveInfo(PSDriveInfo drive, SqliteConnection connection, string databasePath)
            : base(drive)
        {
            Connection = connection;
            DatabasePath = databasePath;
        }

        public SqliteConnection Connection { get; }

        public string DatabasePath { get; }
    }

    /// <summary>
    /// Exposes a SQLite database file as a navigable PowerShell drive:
    ///   drive:\Tables\&lt;table&gt;\&lt;rowid&gt;   rows as objects
    ///   drive:\Views\&lt;view&gt;                view definitions
    ///   drive:\Indexes\&lt;index&gt;             index definitions
    /// Get-ChildItem browses, New-Item/Set-Item/Remove-Item mutate.
    /// </summary>
    [CmdletProvider("PwrSqlite", ProviderCapabilities.ShouldProcess)]
    public sealed class SqliteProvider : NavigationCmdletProvider
    {
        // The three top-level containers under the drive root, mapped to the
        // sqlite_master "type" column they list.
        private const string TablesCategory = "Tables";
        private const string ViewsCategory = "Views";
        private const string IndexesCategory = "Indexes";

        private static readonly string[] Categories = { TablesCategory, ViewsCategory, IndexesCategory };

        private SqliteConnection Connection
        {
            get
            {
                var drive = PSDriveInfo as SqliteDriveInfo;
                if (drive == null)
                {
                    throw new InvalidOperationException(
                        "The PwrSqlite drive is not available in this context.");
                }
                return drive.Connection;
            }
        }

        #region Drive lifetime

        protected override PSDriveInfo NewDrive(PSDriveInfo drive)
        {
            if (drive == null)
            {
                WriteError(new ErrorRecord(
                    new ArgumentNullException(nameof(drive)),
                    "NullDrive", ErrorCategory.InvalidArgument, null));
                return null;
            }

            if (string.IsNullOrWhiteSpace(drive.Root))
            {
                WriteError(new ErrorRecord(
                    new ArgumentException("A PwrSqlite drive requires -Root pointing at a .db file."),
                    "NoRoot", ErrorCategory.InvalidArgument, drive));
                return null;
            }

            // Resolve relative roots against the caller's current location.
            string dbPath = SessionState.Path.GetUnresolvedProviderPathFromPSPath(drive.Root);

            if (!File.Exists(dbPath))
            {
                WriteError(new ErrorRecord(
                    new FileNotFoundException(
                        "SQLite database file not found. Create it first with New-SqliteDatabase.",
                        dbPath),
                    "DatabaseNotFound", ErrorCategory.ObjectNotFound, dbPath));
                return null;
            }

            try
            {
                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = dbPath,
                    // Open an existing database for read/write; never create here.
                    Mode = SqliteOpenMode.ReadWrite,
                    // No pooling: the drive owns a single long-lived connection, and
                    // disposing it on Remove-PSDrive must actually release the file
                    // handle (otherwise the .db stays locked on Windows).
                    Pooling = false,
                };
                var connection = new SqliteConnection(builder.ConnectionString);
                connection.Open();
                return new SqliteDriveInfo(drive, connection, dbPath);
            }
            catch (SqliteException ex)
            {
                WriteError(new ErrorRecord(ex, "OpenFailed", ErrorCategory.OpenError, dbPath));
                return null;
            }
        }

        protected override PSDriveInfo RemoveDrive(PSDriveInfo drive)
        {
            var sqliteDrive = drive as SqliteDriveInfo;
            if (sqliteDrive != null)
            {
                try { sqliteDrive.Connection.Dispose(); }
                catch { /* closing a drive must not throw */ }
            }
            return drive;
        }

        #endregion

        #region Path parsing

        /// <summary>A parsed provider path, split on either separator.</summary>
        private sealed class NodePath
        {
            public string[] Parts;

            public bool IsRoot { get { return Parts.Length == 0; } }
            public string Category { get { return Parts.Length >= 1 ? Parts[0] : null; } }
            public string ObjectName { get { return Parts.Length >= 2 ? Parts[1] : null; } }
            public string RowKey { get { return Parts.Length >= 3 ? Parts[2] : null; } }
            public int Depth { get { return Parts.Length; } }
        }

        private NodePath ParsePath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return new NodePath { Parts = Array.Empty<string>() };
            }

            string normalized = path.Replace('/', '\\');

            // PowerShell hands the provider the drive Root (the .db file path)
            // prepended to the user's path, e.g. "C:\db\x.db\Tables". Strip that
            // prefix so what remains is the in-database path.
            var drive = PSDriveInfo;
            if (drive != null && !string.IsNullOrEmpty(drive.Root))
            {
                string root = drive.Root.Replace('/', '\\');
                if (normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    normalized = normalized.Substring(root.Length);
                }
            }

            string[] raw = normalized.Split('\\');
            var parts = new List<string>();
            foreach (string segment in raw)
            {
                if (!string.IsNullOrEmpty(segment)) { parts.Add(segment); }
            }
            return new NodePath { Parts = parts.ToArray() };
        }

        /// <summary>Returns the canonical casing of a category, or null if unknown.</summary>
        private static string CanonicalCategory(string candidate)
        {
            if (candidate == null) { return null; }
            foreach (string category in Categories)
            {
                if (string.Equals(category, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return category;
                }
            }
            return null;
        }

        private static string CategoryToType(string category)
        {
            if (string.Equals(category, TablesCategory, StringComparison.OrdinalIgnoreCase)) { return "table"; }
            if (string.Equals(category, ViewsCategory, StringComparison.OrdinalIgnoreCase)) { return "view"; }
            if (string.Equals(category, IndexesCategory, StringComparison.OrdinalIgnoreCase)) { return "index"; }
            return null;
        }

        #endregion

        #region SQL helpers

        // Double-quote a SQLite identifier, doubling embedded quotes. Used for
        // table/view/index/column names so they cannot break out of the statement.
        private static string QuoteId(string identifier)
        {
            return "\"" + identifier.Replace("\"", "\"\"") + "\"";
        }

        private SqliteCommand Command(string sql)
        {
            var command = Connection.CreateCommand();
            command.CommandText = sql;
            return command;
        }

        private bool SchemaObjectExists(string type, string name)
        {
            using (var command = Command(
                "SELECT COUNT(*) FROM sqlite_master WHERE type = $t AND name = $n;"))
            {
                command.Parameters.AddWithValue("$t", type);
                command.Parameters.AddWithValue("$n", name);
                return Convert.ToInt64(command.ExecuteScalar()) > 0;
            }
        }

        private IEnumerable<string> SchemaObjectNames(string type)
        {
            using (var command = Command(
                "SELECT name FROM sqlite_master WHERE type = $t AND name NOT LIKE 'sqlite_%' ORDER BY name;"))
            {
                command.Parameters.AddWithValue("$t", type);
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read()) { yield return reader.GetString(0); }
                }
            }
        }

        private string SchemaObjectSql(string type, string name)
        {
            using (var command = Command(
                "SELECT sql FROM sqlite_master WHERE type = $t AND name = $n;"))
            {
                command.Parameters.AddWithValue("$t", type);
                command.Parameters.AddWithValue("$n", name);
                object result = command.ExecuteScalar();
                return result == null || result is DBNull ? null : (string)result;
            }
        }

        private bool RowExists(string table, string rowKey)
        {
            using (var command = Command("SELECT COUNT(*) FROM " + QuoteId(table) + " WHERE rowid = $k;"))
            {
                command.Parameters.AddWithValue("$k", rowKey);
                return Convert.ToInt64(command.ExecuteScalar()) > 0;
            }
        }

        private static PSObject RowToPSObject(SqliteDataReader reader)
        {
            var row = new PSObject();
            for (int i = 0; i < reader.FieldCount; i++)
            {
                string column = reader.GetName(i);
                object value = reader.IsDBNull(i) ? null : reader.GetValue(i);
                row.Properties.Add(new PSNoteProperty(column, value));
            }
            return row;
        }

        // Accept a Hashtable, any IDictionary, or a PSObject/custom object as the
        // column->value map for inserts and updates.
        private static IDictionary<string, object> ToColumnMap(object value)
        {
            var map = new Dictionary<string, object>(StringComparer.Ordinal);

            object unwrapped = value is PSObject ? ((PSObject)value).BaseObject : value;

            var dictionary = unwrapped as IDictionary;
            if (dictionary != null)
            {
                foreach (DictionaryEntry entry in dictionary)
                {
                    map[Convert.ToString(entry.Key)] = entry.Value is PSObject
                        ? ((PSObject)entry.Value).BaseObject
                        : entry.Value;
                }
                return map;
            }

            var pso = value as PSObject ?? (unwrapped != null ? new PSObject(unwrapped) : null);
            if (pso != null)
            {
                foreach (PSPropertyInfo property in pso.Properties)
                {
                    map[property.Name] = property.Value is PSObject
                        ? ((PSObject)property.Value).BaseObject
                        : property.Value;
                }
            }
            return map;
        }

        #endregion

        #region Item queries (read)

        protected override bool IsValidPath(string path)
        {
            // Any syntactically splittable path is accepted; existence is checked
            // separately by ItemExists.
            return true;
        }

        protected override bool ItemExists(string path)
        {
            var node = ParsePath(path);

            if (node.IsRoot) { return true; }

            string category = CanonicalCategory(node.Category);
            if (category == null) { return false; }

            if (node.Depth == 1) { return true; }

            string type = CategoryToType(category);
            if (node.Depth == 2) { return SchemaObjectExists(type, node.ObjectName); }

            // Depth 3: a row, valid only inside a table.
            if (node.Depth == 3 && category == TablesCategory)
            {
                return SchemaObjectExists("table", node.ObjectName)
                    && RowExists(node.ObjectName, node.RowKey);
            }

            return false;
        }

        protected override bool IsItemContainer(string path)
        {
            var node = ParsePath(path);

            if (node.IsRoot) { return true; }

            string category = CanonicalCategory(node.Category);
            if (category == null) { return false; }

            if (node.Depth == 1) { return true; }

            // A table is a container (its rows are children); views, indexes and
            // rows are leaves.
            if (node.Depth == 2 && category == TablesCategory)
            {
                return SchemaObjectExists("table", node.ObjectName);
            }

            return false;
        }

        protected override void GetItem(string path)
        {
            var node = ParsePath(path);

            if (node.IsRoot)
            {
                var root = new PSObject();
                root.Properties.Add(new PSNoteProperty("Database",
                    ((SqliteDriveInfo)PSDriveInfo).DatabasePath));
                WriteItemObject(root, path, true);
                return;
            }

            string category = CanonicalCategory(node.Category);
            if (category == null) { return; }

            if (node.Depth == 1)
            {
                WriteItemObject(category, path, true);
                return;
            }

            string type = CategoryToType(category);

            if (node.Depth == 2)
            {
                if (!SchemaObjectExists(type, node.ObjectName)) { return; }
                WriteItemObject(DescribeSchemaObject(category, type, node.ObjectName),
                    path, category == TablesCategory);
                return;
            }

            if (node.Depth == 3 && category == TablesCategory)
            {
                WriteRow(node.ObjectName, node.RowKey, path);
            }
        }

        private PSObject DescribeSchemaObject(string category, string type, string name)
        {
            var description = new PSObject();
            description.Properties.Add(new PSNoteProperty("Name", name));
            description.Properties.Add(new PSNoteProperty("Type", type));
            description.Properties.Add(new PSNoteProperty("Sql", SchemaObjectSql(type, name)));
            if (category == TablesCategory)
            {
                using (var command = Command("SELECT COUNT(*) FROM " + QuoteId(name) + ";"))
                {
                    description.Properties.Add(new PSNoteProperty("RowCount",
                        Convert.ToInt64(command.ExecuteScalar())));
                }
            }
            return description;
        }

        private void WriteRow(string table, string rowKey, string path)
        {
            using (var command = Command(
                "SELECT rowid AS RowId, * FROM " + QuoteId(table) + " WHERE rowid = $k;"))
            {
                command.Parameters.AddWithValue("$k", rowKey);
                using (var reader = command.ExecuteReader())
                {
                    if (reader.Read()) { WriteItemObject(RowToPSObject(reader), path, false); }
                }
            }
        }

        protected override bool HasChildItems(string path)
        {
            var node = ParsePath(path);

            if (node.IsRoot) { return true; }

            string category = CanonicalCategory(node.Category);
            if (category == null) { return false; }

            if (node.Depth == 1)
            {
                using (var enumerator = SchemaObjectNames(CategoryToType(category)).GetEnumerator())
                {
                    return enumerator.MoveNext();
                }
            }

            if (node.Depth == 2 && category == TablesCategory && SchemaObjectExists("table", node.ObjectName))
            {
                using (var command = Command("SELECT EXISTS(SELECT 1 FROM " + QuoteId(node.ObjectName) + ");"))
                {
                    return Convert.ToInt64(command.ExecuteScalar()) > 0;
                }
            }

            return false;
        }

        protected override void GetChildItems(string path, bool recurse)
        {
            WriteChildren(ParsePath(path), path, recurse);
        }

        private void WriteChildren(NodePath node, string path, bool recurse)
        {
            if (node.IsRoot)
            {
                foreach (string category in Categories)
                {
                    string childPath = Join(path, category);
                    WriteItemObject(category, childPath, true);
                    if (recurse) { WriteChildren(ParsePath(childPath), childPath, true); }
                }
                return;
            }

            string canonical = CanonicalCategory(node.Category);
            if (canonical == null) { return; }

            if (node.Depth == 1)
            {
                string type = CategoryToType(canonical);
                foreach (string name in SchemaObjectNames(type))
                {
                    string childPath = Join(path, name);
                    bool isContainer = canonical == TablesCategory;
                    WriteItemObject(DescribeSchemaObject(canonical, type, name), childPath, isContainer);
                    if (recurse && isContainer) { WriteChildren(ParsePath(childPath), childPath, true); }
                }
                return;
            }

            if (node.Depth == 2 && canonical == TablesCategory && SchemaObjectExists("table", node.ObjectName))
            {
                using (var command = Command(
                    "SELECT rowid AS RowId, * FROM " + QuoteId(node.ObjectName) + " ORDER BY rowid;"))
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        string rowId = Convert.ToString(reader.GetValue(0));
                        WriteItemObject(RowToPSObject(reader), Join(path, rowId), false);
                    }
                }
            }
        }

        protected override void GetChildNames(string path, ReturnContainers returnContainers)
        {
            var node = ParsePath(path);

            if (node.IsRoot)
            {
                foreach (string category in Categories) { WriteItemObject(category, Join(path, category), true); }
                return;
            }

            string canonical = CanonicalCategory(node.Category);
            if (canonical == null) { return; }

            if (node.Depth == 1)
            {
                string type = CategoryToType(canonical);
                bool isContainer = canonical == TablesCategory;
                foreach (string name in SchemaObjectNames(type))
                {
                    WriteItemObject(name, Join(path, name), isContainer);
                }
                return;
            }

            if (node.Depth == 2 && canonical == TablesCategory && SchemaObjectExists("table", node.ObjectName))
            {
                using (var command = Command(
                    "SELECT rowid FROM " + QuoteId(node.ObjectName) + " ORDER BY rowid;"))
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        string rowId = Convert.ToString(reader.GetValue(0));
                        WriteItemObject(rowId, Join(path, rowId), false);
                    }
                }
            }
        }

        private static string Join(string parent, string child)
        {
            if (string.IsNullOrEmpty(parent)) { return child; }
            return parent.TrimEnd('\\') + "\\" + child;
        }

        #endregion

        #region Item mutation (write)

        protected override void NewItem(string path, string itemTypeName, object newItemValue)
        {
            var node = ParsePath(path);
            string category = CanonicalCategory(node.Category);

            if (category == null || node.Depth != 2)
            {
                WriteError(new ErrorRecord(
                    new ArgumentException(
                        "New-Item target must be a schema object, e.g. drive:\\Tables\\Name."),
                    "InvalidNewItemPath", ErrorCategory.InvalidArgument, path));
                return;
            }

            // Default the item type from the category when the caller omits -ItemType.
            string effectiveType = itemTypeName;
            if (string.IsNullOrEmpty(effectiveType))
            {
                if (category == TablesCategory) { effectiveType = "Table"; }
                else if (category == ViewsCategory) { effectiveType = "View"; }
                else if (category == IndexesCategory) { effectiveType = "Index"; }
            }

            if (string.Equals(effectiveType, "Row", StringComparison.OrdinalIgnoreCase))
            {
                InsertRow(node.ObjectName, newItemValue, path);
                return;
            }

            CreateSchemaObject(category, effectiveType, node.ObjectName, newItemValue, path);
        }

        private void CreateSchemaObject(string category, string effectiveType, string name, object value, string path)
        {
            string definition = value == null ? null : Convert.ToString(
                value is PSObject ? ((PSObject)value).BaseObject : value);

            string sql;
            if (string.Equals(effectiveType, "Table", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(definition))
                {
                    WriteError(new ErrorRecord(
                        new ArgumentException("Creating a table needs -Value with the column definitions, e.g. 'id INTEGER PRIMARY KEY, name TEXT'."),
                        "NoColumns", ErrorCategory.InvalidArgument, path));
                    return;
                }
                sql = "CREATE TABLE " + QuoteId(name) + " (" + definition + ");";
            }
            else if (string.Equals(effectiveType, "View", StringComparison.OrdinalIgnoreCase))
            {
                sql = "CREATE VIEW " + QuoteId(name) + " AS " + definition;
            }
            else if (string.Equals(effectiveType, "Index", StringComparison.OrdinalIgnoreCase))
            {
                // -Value is the "<table>(<columns>)" clause.
                sql = "CREATE INDEX " + QuoteId(name) + " ON " + definition;
            }
            else
            {
                WriteError(new ErrorRecord(
                    new ArgumentException("Unknown -ItemType '" + effectiveType + "'. Use Table, View, Index or Row."),
                    "UnknownItemType", ErrorCategory.InvalidArgument, path));
                return;
            }

            if (!ShouldProcess(path, "New " + effectiveType)) { return; }

            using (var command = Command(sql)) { command.ExecuteNonQuery(); }

            string type = CategoryToType(category);
            WriteItemObject(DescribeSchemaObject(category, type, name), path, category == TablesCategory);
        }

        private void InsertRow(string table, object value, string tablePath)
        {
            if (!SchemaObjectExists("table", table))
            {
                WriteError(new ErrorRecord(
                    new ItemNotFoundException("No such table: " + table),
                    "NoTable", ErrorCategory.ObjectNotFound, tablePath));
                return;
            }

            IDictionary<string, object> columns = ToColumnMap(value);
            if (columns.Count == 0)
            {
                WriteError(new ErrorRecord(
                    new ArgumentException("Inserting a row needs -Value with a hashtable of column = value pairs."),
                    "NoRowValues", ErrorCategory.InvalidArgument, tablePath));
                return;
            }

            var columnList = new StringBuilder();
            var valueList = new StringBuilder();
            int index = 0;
            var parameters = new List<SqliteParameter>();
            foreach (var pair in columns)
            {
                if (index > 0) { columnList.Append(", "); valueList.Append(", "); }
                columnList.Append(QuoteId(pair.Key));
                string parameterName = "$p" + index;
                valueList.Append(parameterName);
                parameters.Add(new SqliteParameter(parameterName, pair.Value ?? DBNull.Value));
                index++;
            }

            string sql = "INSERT INTO " + QuoteId(table) + " (" + columnList + ") VALUES (" + valueList + ");";

            if (!ShouldProcess(tablePath, "Insert row")) { return; }

            long rowId;
            using (var command = Command(sql))
            {
                command.Parameters.AddRange(parameters.ToArray());
                command.ExecuteNonQuery();
            }
            using (var command = Command("SELECT last_insert_rowid();"))
            {
                rowId = Convert.ToInt64(command.ExecuteScalar());
            }

            WriteRow(table, rowId.ToString(), Join(tablePath, rowId.ToString()));
        }

        protected override void SetItem(string path, object value)
        {
            var node = ParsePath(path);
            string category = CanonicalCategory(node.Category);

            if (category != TablesCategory || node.Depth != 3)
            {
                WriteError(new ErrorRecord(
                    new ArgumentException("Set-Item only updates a row, e.g. drive:\\Tables\\Name\\<rowid>."),
                    "InvalidSetItemPath", ErrorCategory.InvalidArgument, path));
                return;
            }

            IDictionary<string, object> columns = ToColumnMap(value);
            if (columns.Count == 0)
            {
                WriteError(new ErrorRecord(
                    new ArgumentException("Updating a row needs -Value with a hashtable of column = value pairs."),
                    "NoRowValues", ErrorCategory.InvalidArgument, path));
                return;
            }

            var assignments = new StringBuilder();
            int index = 0;
            var parameters = new List<SqliteParameter>();
            foreach (var pair in columns)
            {
                if (index > 0) { assignments.Append(", "); }
                string parameterName = "$p" + index;
                assignments.Append(QuoteId(pair.Key)).Append(" = ").Append(parameterName);
                parameters.Add(new SqliteParameter(parameterName, pair.Value ?? DBNull.Value));
                index++;
            }

            string sql = "UPDATE " + QuoteId(node.ObjectName) + " SET " + assignments + " WHERE rowid = $k;";

            if (!ShouldProcess(path, "Update row")) { return; }

            using (var command = Command(sql))
            {
                command.Parameters.AddRange(parameters.ToArray());
                command.Parameters.AddWithValue("$k", node.RowKey);
                command.ExecuteNonQuery();
            }

            WriteRow(node.ObjectName, node.RowKey, path);
        }

        protected override void RemoveItem(string path, bool recurse)
        {
            var node = ParsePath(path);
            string category = CanonicalCategory(node.Category);

            if (category == null || node.Depth < 2)
            {
                WriteError(new ErrorRecord(
                    new ArgumentException("Remove-Item target must be a schema object or a row."),
                    "InvalidRemovePath", ErrorCategory.InvalidArgument, path));
                return;
            }

            // A row.
            if (node.Depth == 3 && category == TablesCategory)
            {
                if (!ShouldProcess(path, "Delete row")) { return; }
                using (var command = Command("DELETE FROM " + QuoteId(node.ObjectName) + " WHERE rowid = $k;"))
                {
                    command.Parameters.AddWithValue("$k", node.RowKey);
                    command.ExecuteNonQuery();
                }
                return;
            }

            if (node.Depth != 2)
            {
                WriteError(new ErrorRecord(
                    new ArgumentException("Remove-Item target is not valid at this depth."),
                    "InvalidRemovePath", ErrorCategory.InvalidArgument, path));
                return;
            }

            // A schema object: DROP it.
            string keyword;
            if (category == TablesCategory) { keyword = "TABLE"; }
            else if (category == ViewsCategory) { keyword = "VIEW"; }
            else { keyword = "INDEX"; }

            if (!ShouldProcess(path, "Drop " + keyword)) { return; }
            using (var command = Command("DROP " + keyword + " " + QuoteId(node.ObjectName) + ";"))
            {
                command.ExecuteNonQuery();
            }
        }

        #endregion
    }
}
