using System.Diagnostics;
using System.Runtime.InteropServices;
using RTXLens.Plugins.GenericNvidia.Contracts.Devices;
using Vortice;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace RTXLens.App.Platform;

internal sealed class IdentificationProbe : IDisposable
{
    private readonly Process _process;

    public IdentificationProbe(string address)
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } path || !NvidiaPciIdentity.TryParse(address, out _))
        {
            throw new NotSupportedException("The selected adapter cannot be tested. Try observing existing activity.");
        }

        _process = Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            ArgumentList = { "--identify-gpu", address }
        }) ?? throw new IOException("Unable to start GPU identification.");
    }

    public async Task ReadyAsync(CancellationToken token)
    {
        if (await _process.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(8), token) != "Ready")
        {
            throw new IOException("Unable to open the exact Direct3D adapter. Try observing existing activity.");
        }
    }

    public async Task PulseAsync(int level, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        await _process.StandardInput.WriteLineAsync(level.ToString(System.Globalization.CultureInfo.InvariantCulture));

        if (await _process.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(1), token) != "Done")
        {
            throw new IOException("GPU identification stopped before the batch completed.");
        }
    }

    public void Dispose()
    {
        using (_process)
        {
            _process.StandardInput.Close();

            if (!_process.WaitForExit(150))
            {
                _process.Kill();
            }
        }
    }

    public static async Task RunAsync(string address)
    {
        try
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(36));
            using var adapter = FindAdapter(address);

            D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.None, [FeatureLevel.Level_11_0], out var device, out ID3D11DeviceContext context).CheckError();

            using var gpu = device;
            using var commands = context;

            var code = Compiler.Compile("""
                RWTexture2D<float> result : register(u0);
                [numthreads(8, 8, 1)]
                void main(uint3 id : SV_DispatchThreadID)
                {
                    float v = id.x * 0.0007 + id.y * 0.0003;
                    [loop] for (int i = 0; i < 512; ++i) v = frac(v * 1.71 + 0.213);
                    result[id.xy] = v;
                }
                """, "main", "Identify", "cs_5_0");

            using var shader = gpu.CreateComputeShader(code.Span);
            using var texture = gpu.CreateTexture2D(new Texture2DDescription
            {
                Width = 512,
                Height = 512,
                Format = Format.R32_Float,
                ArraySize = 1,
                MipLevels = 1,
                SampleDescription = new(1, 0),
                BindFlags = BindFlags.UnorderedAccess
            });

            using var view = gpu.CreateUnorderedAccessView(texture);
            using var completed = gpu.CreateQuery(QueryType.Event);

            commands.CSSetShader(shader);
            commands.CSSetUnorderedAccessView(0, view);

            Console.WriteLine("Ready");

            using var input = new StreamReader(Console.OpenStandardInput());

            while (!timeout.IsCancellationRequested)
            {
                var response = await input.ReadLineAsync(timeout.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(2), timeout.Token);
                if (response is not ("0" or "1" or "2" or "3"))
                {
                    break;
                }

                var level = response[0] - '0';
                var batch = Stopwatch.StartNew();

                while (batch.ElapsedMilliseconds < 200 && !timeout.IsCancellationRequested)
                {
                    if (level != 0)
                    {
                        for (var i = 0; i < level * 4; i++)
                        {
                            commands.Dispatch(64, 64, 1);
                        }

                        commands.End(completed);
                        commands.Flush();

                        while (!commands.IsDataAvailable(completed))
                        {
                            timeout.Token.ThrowIfCancellationRequested();
                            Thread.Sleep(1);
                        }
                    }

                    Thread.Sleep(5);
                }

                Console.WriteLine("Done");
            }
        }
        catch (Exception)
        {
            Environment.ExitCode = 1;
        }
    }

    private static IDXGIAdapter1 FindAdapter(string address)
    {
        if (!NvidiaPciIdentity.TryParse(address, out var expected))
        {
            throw new ArgumentException("Invalid adapter.");
        }

        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        uint? match = null;

        for (uint index = 0; factory.EnumAdapters1(index, out var adapter).Success; index++)
        {
            using (adapter)
            {
                var info = adapter.Description1;

                if (info.VendorId == 0x10de && ((info.DeviceId << 16) | info.VendorId) == expected.DeviceId
                                            && info.SubsystemId == expected.SubsystemId && Matches(info.Luid, expected.Bus, expected.Slot))
                {
                    if (match is not null)
                    {
                        throw new IOException("Duplicate adapter address.");
                    }
                    match = index;
                }
            }
        }

        if (match is null || !factory.IsCurrent)
        {
            throw new IOException("The adapter is unavailable.");
        }

        factory.EnumAdapters1(match.Value, out var selected).CheckError();
        return selected;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAdapter
    {
        public Luid Luid;
        public uint Handle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Query
    {
        public uint Handle;
        public int Type;
        public nint Data;
        public uint Size;
    }

    private static bool Matches(Luid luid, uint bus, uint slot)
    {
        var open = new OpenAdapter { Luid = luid };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0)
        {
            return false;
        }

        var address = Marshal.AllocHGlobal(12);
        try
        {
            var query = new Query { Handle = open.Handle, Type = 6, Data = address, Size = 12 };

            return D3DKMTQueryAdapterInfo(ref query) == 0 && Marshal.ReadInt32(address) == bus
                && Marshal.ReadInt32(address, 4) == slot && Marshal.ReadInt32(address, 8) == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(address);
            D3DKMTCloseAdapter(ref open.Handle);
        }
    }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter adapter);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref Query query);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref uint handle);
}
