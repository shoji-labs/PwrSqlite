using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PwrSqlite
{
    /// <summary>
    /// Teaches the SQLitePCLRaw provider how to find its native e_sqlite3 engine.
    ///
    /// PowerShell 7 loads this module's assemblies into a per-module
    /// AssemblyLoadContext and honours the module's .deps.json for MANAGED
    /// dependencies, but it does not apply the deps.json native search paths. So
    /// the provider's [DllImport("e_sqlite3")] fails to find
    /// runtimes/&lt;rid&gt;/native/e_sqlite3.* on its own. The module initializer
    /// below registers a DllImportResolver that loads the right native for the
    /// running OS and architecture from our published runtimes/ folder.
    /// </summary>
    internal static class SqliteNativeLoader
    {
        [ModuleInitializer]
        internal static void Init()
        {
            // Referencing the provider type forces its assembly to load, and that
            // assembly is the one that declares the e_sqlite3 P/Invoke, so it is
            // where the resolver must be attached.
            Assembly providerAssembly = typeof(SQLitePCL.SQLite3Provider_e_sqlite3).Assembly;
            NativeLibrary.SetDllImportResolver(providerAssembly, Resolve);
        }

        private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (!string.Equals(libraryName, "e_sqlite3", StringComparison.OrdinalIgnoreCase))
            {
                return IntPtr.Zero;
            }

            string baseDirectory = Path.GetDirectoryName(typeof(SqliteNativeLoader).Assembly.Location);
            if (string.IsNullOrEmpty(baseDirectory)) { return IntPtr.Zero; }

            string fileName;
            string osToken;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                fileName = "e_sqlite3.dll";
                osToken = "win";
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                fileName = "libe_sqlite3.dylib";
                osToken = "osx";
            }
            else
            {
                fileName = "libe_sqlite3.so";
                osToken = "linux";
            }

            string arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(); // x64, x86, arm64, arm

            // Try the most specific RID folders first, then fall back to the OS
            // default search (last candidate = the bare name).
            string runtimes = Path.Combine(baseDirectory, "runtimes");
            foreach (string rid in new[]
                     {
                         osToken + "-" + arch,            // e.g. win-x64, linux-arm64, osx-arm64
                         osToken + "-musl-" + arch,       // musl libc variants on Linux
                     })
            {
                string candidate = Path.Combine(runtimes, rid, "native", fileName);
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out IntPtr handle))
                {
                    return handle;
                }
            }

            // Last resort: let the OS resolve it from its default search path.
            return NativeLibrary.TryLoad(fileName, out IntPtr fallback) ? fallback : IntPtr.Zero;
        }
    }
}
