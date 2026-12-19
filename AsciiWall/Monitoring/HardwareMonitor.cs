using System.Runtime.InteropServices;

namespace AsciiWall.Monitoring;

/// <summary>Uma leitura dos recursos do sistema. Imutável: o thread de render só lê.</summary>
internal sealed record HardwareSnapshot(
    float Cpu, float Ram, ulong RamUsed, ulong RamTotal,
    float Gpu, ulong VramUsed, ulong VramTotal, float? GpuTemp, float? CpuTemp,
    float Disk, double DiskBytesPerSec,
    double NetDownPerSec, double NetUpPerSec,
    TimeSpan Uptime,
    float[] CpuHistory, float[] GpuHistory, float[] NetHistory)
{
    public bool HasGpu => VramTotal > 0 || Gpu > 0;
}

/// <summary>
/// Lê CPU, RAM, GPU, VRAM, disco e rede uma vez por segundo, num timer próprio, pelos contadores
/// de desempenho do Windows (PDH), os mesmos do Gerenciador de Tarefas. Não exige administrador.
/// </summary>
internal sealed class HardwareMonitor : IDisposable
{
    public const int HistoryLength = 60;

    private readonly System.Threading.Timer _timer;
    private readonly object _gate = new();
    private nint _query;
    private nint _cpu, _gpuEngines, _vram, _diskIdle, _diskBytes, _netDown, _netUp;
    private readonly ulong _vramTotal;
    private readonly GpuSensor? _gpuSensor;
    private readonly string? _gpuLuid; // "luid_0x00000000_0x00015598", como aparece nos contadores
    private readonly Queue<float> _cpuHist = new(), _gpuHist = new(), _netHist = new();
    private double _netPeak = 1_000_000; // escala do gráfico de rede: acompanha o pico, desce devagar
    private bool _disposed;

    public HardwareSnapshot? Latest { get; private set; }

    public HardwareMonitor()
    {
        (_vramTotal, var luid) = MainGpu();
        if (luid is { } l)
        {
            _gpuSensor = GpuSensor.Open(l);
            _gpuLuid = $"luid_0x{(uint)(l >> 32):x8}_0x{(uint)l:x8}";
        }
        if (Pdh.PdhOpenQuery(null, 0, out _query) == 0)
        {
            _cpu = Add(@"\Processor Information(_Total)\% Processor Utility") ?? Add(@"\Processor(_Total)\% Processor Time") ?? 0;
            _gpuEngines = Add(@"\GPU Engine(*)\Utilization Percentage") ?? 0;
            _vram = Add(@"\GPU Adapter Memory(*)\Dedicated Usage") ?? 0;
            _diskIdle = Add(@"\PhysicalDisk(_Total)\% Idle Time") ?? 0;
            _diskBytes = Add(@"\PhysicalDisk(_Total)\Disk Bytes/sec") ?? 0;
            _netDown = Add(@"\Network Interface(*)\Bytes Received/sec") ?? 0;
            _netUp = Add(@"\Network Interface(*)\Bytes Sent/sec") ?? 0;
            Pdh.PdhCollectQueryData(_query); // contadores de taxa precisam de duas amostras
        }
        else
        {
            Log.Error("PDH indisponível: o monitor de hardware mostrará só a memória.");
            _query = 0;
        }
        _timer = new System.Threading.Timer(_ => Sample(), null, 1000, 1000);
    }

    private nint? Add(string path) =>
        Pdh.PdhAddEnglishCounter(_query, path, 0, out nint counter) == 0 ? counter : null;

    private void Sample()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                if (_query != 0) Pdh.PdhCollectQueryData(_query);

                float cpu = Math.Clamp((float)Pdh.Single(_cpu), 0f, 100f);
                float disk = _diskIdle == 0 ? 0f : Math.Clamp(100f - (float)Pdh.Single(_diskIdle), 0f, 100f);
                double diskBytes = Pdh.Single(_diskBytes);
                double down = Pdh.Sum(_netDown), up = Pdh.Sum(_netUp);

                // Uso da GPU = motor gráfico/de cálculo mais ocupado da placa principal (como o Adrenalin e
                // o Afterburner). Fica de fora o decodificador de vídeo: é um circuito à parte e alguns
                // drivers o informam ~100% ocupado durante qualquer vídeo, sem pesar no desempenho.
                var engines = new Dictionary<string, double>();
                foreach (var (name, value) in Pdh.Array(_gpuEngines))
                {
                    if (_gpuLuid is not null && !name.Contains(_gpuLuid, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!IsRenderEngine(name)) continue;
                    int k = name.IndexOf("_luid", StringComparison.Ordinal);
                    string key = k >= 0 ? name[k..] : name;
                    engines[key] = engines.GetValueOrDefault(key) + value;
                }
                float gpu = engines.Count == 0 ? 0f : Math.Clamp((float)engines.Values.Max(), 0f, 100f);
                ulong vramUsed = 0;
                foreach (var (name, value) in Pdh.Array(_vram))
                {
                    if (_gpuLuid is not null && !name.Contains(_gpuLuid, StringComparison.OrdinalIgnoreCase)) continue;
                    vramUsed = Math.Max(vramUsed, (ulong)Math.Max(0, value));
                }

                var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                GlobalMemoryStatusEx(ref mem);
                ulong ramUsed = mem.ullTotalPhys - mem.ullAvailPhys;

                _netPeak = Math.Max(Math.Max(down, 250_000), _netPeak * 0.97);
                Push(_cpuHist, cpu / 100f);
                Push(_gpuHist, gpu / 100f);
                Push(_netHist, (float)Math.Min(1, down / _netPeak));

                Latest = new HardwareSnapshot(
                    cpu, mem.dwMemoryLoad, ramUsed, mem.ullTotalPhys,
                    gpu, vramUsed, _vramTotal, _gpuSensor?.Temperature(), null,
                    disk, diskBytes, down, up,
                    TimeSpan.FromMilliseconds(Environment.TickCount64),
                    [.. _cpuHist], [.. _gpuHist], [.. _netHist]);
            }
            catch (Exception ex)
            {
                Log.Error("Falha ao ler os recursos do sistema", ex);
            }
        }
    }

    private static bool IsRenderEngine(string instance)
    {
        int at = instance.LastIndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return false;
        string type = instance[(at + 8)..];
        return type.StartsWith("3d", StringComparison.OrdinalIgnoreCase)
            || type.Contains("compute", StringComparison.OrdinalIgnoreCase)
            || type.Contains("graphics", StringComparison.OrdinalIgnoreCase);
    }

    private static void Push(Queue<float> q, float v)
    {
        q.Enqueue(v);
        while (q.Count > HistoryLength) q.Dequeue();
    }

    /// <summary>Placa de vídeo principal: a com mais VRAM dedicada (ignora o adaptador de software).</summary>
    private static (ulong Vram, long? Luid) MainGpu()
    {
        try
        {
            using var factory = Vortice.DXGI.DXGI.CreateDXGIFactory1<Vortice.DXGI.IDXGIFactory1>();
            ulong best = 0;
            long? luid = null;
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
            {
                using (adapter)
                {
                    var desc = adapter.Description1;
                    if ((desc.Flags & Vortice.DXGI.AdapterFlags.Software) != 0 || (ulong)desc.DedicatedVideoMemory <= best) continue;
                    best = (ulong)desc.DedicatedVideoMemory;
                    luid = ((long)desc.Luid.HighPart << 32) | desc.Luid.LowPart;
                }
            }
            return (best, luid);
        }
        catch
        {
            return (0, null);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer.Dispose();
            if (_query != 0) Pdh.PdhCloseQuery(_query);
            _gpuSensor?.Dispose();
            _query = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);
}

/// <summary>
/// Temperatura da GPU pela interface do kernel gráfico (D3DKMT), a mesma que o Gerenciador de
/// Tarefas usa. Não exige administrador; depende de o driver informar (WDDM 2.4+).
/// </summary>
internal sealed class GpuSensor : IDisposable
{
    private const int KMTQAITYPE_ADAPTERPERFDATA = 62;
    private uint _adapter;

    [StructLayout(LayoutKind.Sequential)]
    private struct OPENADAPTERFROMLUID { public long AdapterLuid; public uint hAdapter; }

    [StructLayout(LayoutKind.Sequential)]
    private struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public nint pPrivateDriverData; public uint PrivateDriverDataSize; }

    /// <summary>D3DKMT_ADAPTER_PERFDATA: temperatura em décimos de grau Celsius.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct ADAPTER_PERFDATA
    {
        [FieldOffset(0)] public uint PhysicalAdapterIndex;
        [FieldOffset(48)] public uint FanRPM;
        [FieldOffset(52)] public uint Power;
        [FieldOffset(56)] public uint Temperature;
    }

    [DllImport("gdi32.dll")] private static extern int D3DKMTOpenAdapterFromLuid(ref OPENADAPTERFROMLUID open);
    [DllImport("gdi32.dll")] private static extern unsafe int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO query);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref uint adapter);

    public static GpuSensor? Open(long luid)
    {
        var open = new OPENADAPTERFROMLUID { AdapterLuid = luid };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0) return null;
        var sensor = new GpuSensor { _adapter = open.hAdapter };
        if (sensor.Temperature() is null) { sensor.Dispose(); return null; } // driver não informa
        return sensor;
    }

    public unsafe float? Temperature()
    {
        if (_adapter == 0) return null;
        var perf = new ADAPTER_PERFDATA();
        var query = new QUERYADAPTERINFO
        {
            hAdapter = _adapter,
            Type = KMTQAITYPE_ADAPTERPERFDATA,
            pPrivateDriverData = (nint)(&perf),
            PrivateDriverDataSize = (uint)sizeof(ADAPTER_PERFDATA),
        };
        if (D3DKMTQueryAdapterInfo(ref query) != 0 || perf.Temperature == 0) return null;
        return perf.Temperature / 10f;
    }

    public void Dispose()
    {
        if (_adapter == 0) return;
        D3DKMTCloseAdapter(ref _adapter);
        _adapter = 0;
    }
}

/// <summary>P/Invoke mínimo da Performance Data Helper.</summary>
internal static class Pdh
{
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_FMT_NOCAP100 = 0x00008000;
    private const uint PDH_MORE_DATA = 0x800007D2;
    private const uint Format = PDH_FMT_DOUBLE | PDH_FMT_NOCAP100;

    [StructLayout(LayoutKind.Explicit)]
    private struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double doubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM
    {
        public nint szName;
        public PDH_FMT_COUNTERVALUE FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhOpenQuery(string? dataSource, nint userData, out nint query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhAddEnglishCounter(nint query, string path, nint userData, out nint counter);

    [DllImport("pdh.dll")]
    public static extern uint PdhCollectQueryData(nint query);

    [DllImport("pdh.dll")]
    public static extern uint PdhCloseQuery(nint query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint bufferSize, out uint itemCount, nint buffer);

    public static double Single(nint counter)
    {
        if (counter == 0) return 0;
        return PdhGetFormattedCounterValue(counter, Format, out _, out var v) == 0 && v.CStatus <= 1 ? v.doubleValue : 0;
    }

    public static double Sum(nint counter)
    {
        double sum = 0;
        foreach (var (_, value) in Array(counter)) sum += value;
        return sum;
    }

    public static List<(string Name, double Value)> Array(nint counter)
    {
        var result = new List<(string, double)>();
        if (counter == 0) return result;

        uint size = 0;
        uint status = PdhGetFormattedCounterArray(counter, Format, ref size, out _, 0);
        if (status != PDH_MORE_DATA || size == 0) return result;

        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, Format, ref size, out uint count, buffer) != 0) return result;
            int stride = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buffer + i * stride);
                if (item.FmtValue.CStatus > 1) continue; // PDH_CSTATUS_VALID_DATA / NEW_DATA
                result.Add((Marshal.PtrToStringUni(item.szName) ?? "", item.FmtValue.doubleValue));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return result;
    }
}
