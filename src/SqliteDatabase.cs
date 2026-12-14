using System.IO;
using Microsoft.Data.Sqlite;

namespace PwrSqlite
{
    /// <summary>
    /// Creation of a SQLite database file. Lives in this assembly so that
    /// PowerShell script can call it as [PwrSqlite.SqliteDatabase]::Create(...)
    /// without needing Microsoft.Data.Sqlite to be resolvable from the caller's
    /// own load context - that dependency is private to this module's ALC.
    /// </summary>
    public static class SqliteDatabase
    {
        /// <summary>
        /// Create a new SQLite database file and return its full path. Optionally
        /// runs an initial SQL script (e.g. CREATE TABLE statements) against it.
        /// </summary>
        public static string Create(string path, string initialSql)
        {
            string fullPath = Path.GetFullPath(path);

            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = fullPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                // No pooling so the file handle is released as soon as we are done
                // creating it, leaving the new .db free to mount, move or delete.
                Pooling = false,
            };

            using (var connection = new SqliteConnection(builder.ConnectionString))
            {
                connection.Open();

                // Touch the database so an on-disk file header is written even
                // when no initial SQL is supplied.
                using (var pragma = connection.CreateCommand())
                {
                    pragma.CommandText = "PRAGMA user_version;";
                    pragma.ExecuteScalar();
                }

                if (!string.IsNullOrWhiteSpace(initialSql))
                {
                    using (var command = connection.CreateCommand())
                    {
                        command.CommandText = initialSql;
                        command.ExecuteNonQuery();
                    }
                }
            }

            return fullPath;
        }
    }
}
