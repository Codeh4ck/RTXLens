using System.Runtime.InteropServices;

namespace RTXLens.Service.Fleet;

internal sealed class FleetDatabase : IDisposable
{
    private nint _handle;

    public FleetDatabase(string path)
    {
        try
        {
            Check(sqlite3_open_v2(path, out _handle, 2 | 4, 0)); // READWRITE | CREATE
            Execute("PRAGMA cache_size = -512");
            Execute("PRAGMA temp_store = MEMORY");
            Execute("PRAGMA busy_timeout = 1500");
            Execute("PRAGMA secure_delete = FAST");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Execute(string sql, params string[] parameters) => Run(sql, null, parameters);

    public void Query(string sql, Action<long, string> read, params string[] parameters) => Run(sql, read, parameters);

    private void Run(string sql, Action<long, string>? read, string[] parameters)
    {
        Check(sqlite3_prepare16_v2(_handle, sql, -1, out var statement, 0));

        try
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                Check(sqlite3_bind_text16(statement, i + 1, parameters[i], -1, -1));
            }

            int result;
            while ((result = sqlite3_step(statement)) == 100)
            {
                read?.Invoke(sqlite3_column_int64(statement, 0), Marshal.PtrToStringUni(sqlite3_column_text16(statement, 1)) ?? string.Empty);
            }

            if (result != 101)
            {
                Check(result);
            }
        }
        finally
        {
            sqlite3_finalize(statement);
        }
    }

    private void Check(int result)
    {
        if (result != 0)
        {
            throw new IOException($"Fleet storage error {result}. {Marshal.PtrToStringUni(sqlite3_errmsg16(_handle))}");
        }
    }

    public void Dispose()
    {
        if (_handle != 0)
        {
            sqlite3_close(_handle);
            _handle = 0;
        }
    }

    private const string Library = "winsqlite3.dll";

    [DllImport(Library, ExactSpelling = true)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);

    [DllImport(Library, ExactSpelling = true)]
    private static extern int sqlite3_close(nint db);

    [DllImport(Library, ExactSpelling = true)]
    private static extern nint sqlite3_errmsg16(nint db);

    [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int sqlite3_prepare16_v2(nint db, string sql, int bytes, out nint statement, nint tail);

    [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int sqlite3_bind_text16(nint statement, int index, string value, int bytes, nint destructor);

    [DllImport(Library, ExactSpelling = true)]
    private static extern int sqlite3_step(nint statement);

    [DllImport(Library, ExactSpelling = true)]
    private static extern int sqlite3_finalize(nint statement);

    [DllImport(Library, ExactSpelling = true)]
    private static extern long sqlite3_column_int64(nint statement, int index);

    [DllImport(Library, ExactSpelling = true)]
    private static extern nint sqlite3_column_text16(nint statement, int index);
}
