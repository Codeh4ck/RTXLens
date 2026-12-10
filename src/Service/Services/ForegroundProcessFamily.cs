using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RTXLens.Service.Services;

internal sealed class ForegroundProcessFamily
{
    private readonly int _owner;
    private readonly TimeProvider _clock;
    private HashSet<int> _processes;
    private long _lastSnapshot;

    internal ForegroundProcessFamily(int owner, TimeProvider clock)
    {
        _owner = owner;
        _clock = clock;

        var snapshot = TakeSnapshot();
        ExecutableName = snapshot.Find(entry => entry.ProcessId == owner).ExecutableName;

        _processes = FindMembers(snapshot, owner, ExecutableName);
        _lastSnapshot = clock.GetTimestamp();
    }

    internal string? ExecutableName { get; }

    internal bool Contains(int processId)
    {
        if (_clock.GetElapsedTime(_lastSnapshot) >= TimeSpan.FromSeconds(1))
        {
            _processes = FindMembers(TakeSnapshot(), _owner, ExecutableName);
            _lastSnapshot = _clock.GetTimestamp();
        }

        return _processes.Contains(processId);
    }

    internal readonly record struct Entry(int ProcessId, int ParentProcessId, string? ExecutableName);

    internal static HashSet<int> FindMembers(IReadOnlyList<Entry> snapshot, int owner, string? executable)
    {
        if (executable is null || !snapshot.Any(entry => entry.ProcessId == owner &&
            string.Equals(entry.ExecutableName, executable, StringComparison.OrdinalIgnoreCase)))
        {
            return [];
        }

        var children = snapshot.ToLookup(entry => entry.ParentProcessId);

        HashSet<int> members = [owner];
        HashSet<int> visited = [owner];

        var pending = new Queue<int>();
        pending.Enqueue(owner);

        while (pending.TryDequeue(out var parent))
        {
            foreach (var child in children[parent])
            {
                if (!visited.Add(child.ProcessId))
                {
                    continue;
                }

                pending.Enqueue(child.ProcessId);
                if (string.Equals(child.ExecutableName, executable, StringComparison.OrdinalIgnoreCase))
                {
                    members.Add(child.ProcessId);
                }
            }
        }

        return members;
    }

    private static List<Entry> TakeSnapshot()
    {
        const uint snapshotProcesses = 2;
        using var snapshot = CreateToolhelp32Snapshot(snapshotProcesses, 0);
        var entry = new NativeEntry { Size = (uint)Marshal.SizeOf<NativeEntry>() };

        if (snapshot.IsInvalid || !Process32First(snapshot, ref entry))
        {
            return [];
        }

        var processes = new List<Entry>();

        do
        {
            processes.Add(new Entry(entry.ProcessId, entry.ParentProcessId, entry.ExecutableName));
        }
        while (Process32Next(snapshot, ref entry));

        return processes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeEntry
    {
        public uint Size;
        public uint Usage;
        public int ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public int ParentProcessId;
        public int BasePriority;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExecutableName;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref NativeEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref NativeEntry entry);
}
