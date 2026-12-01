using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace DynamicIsland;

public sealed record ProcessUsage(string Name, double CpuPercent, double MemoryMb);

public sealed record SystemMetrics(
    double CpuPercent,
    double MemUsedGb, double MemTotalGb,
    string DiskName, double DiskFreeGb, double DiskTotalGb,
    double? TemperatureC)
{
    /// <summary>Rede e processos só são lidos quando a página Sistema está visível.</summary>
    public bool HasDetails { get; init; }
    public double DownloadBytesPerSecond { get; init; }
    public double UploadBytesPerSecond { get; init; }
    public IReadOnlyList<ProcessUsage> TopProcesses { get; init; } = Array.Empty<ProcessUsage>();
}

/// <summary>Leituras rápidas do sistema: bateria, volume, CPU, memória, disco, rede e processos.</summary>
public static class SystemInfo
{
    // ---------- Bateria e volume ----------

    /// <summary>Retorna null quando o computador não tem bateria.</summary>
    public static (int Percent, bool Charging)? GetBattery()
    {
        if (!GetSystemPowerStatus(out SYSTEM_POWER_STATUS status)) return null;
        if ((status.BatteryFlag & 128) != 0 || status.BatteryFlag == 255 || status.BatteryLifePercent > 100)
            return null;

        return (status.BatteryLifePercent, status.ACLineStatus == 1);
    }

    /// <summary>Retorna null se não houver dispositivo de saída de áudio.</summary>
    public static (int Percent, bool Muted)? GetVolume()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? endpoint = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out device) != 0 || device is null)
                return null;

            Guid iid = typeof(IAudioEndpointVolume).GUID;
            if (device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out endpoint) != 0 || endpoint is null)
                return null;

            var volume = (IAudioEndpointVolume)endpoint;
            volume.GetMasterVolumeLevelScalar(out float level);
            volume.GetMute(out bool muted);
            return ((int)Math.Round(level * 100), muted);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (endpoint is not null) Marshal.ReleaseComObject(endpoint);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    // ---------- CPU, memória, disco e temperatura ----------

    private static readonly object MetricsGate = new();
    private static long _prevIdle, _prevKernel, _prevUser;
    private static double _lastCpu;
    private static PerformanceCounter[]? _tempCounters;
    private static bool _tempUnavailable;

    /// <param name="includeDetails">Inclui velocidade de rede e processos mais pesados (leituras mais caras).</param>
    public static SystemMetrics GetMetrics(bool includeDetails)
    {
        lock (MetricsGate)
        {
            // CPU: fração de tempo não ocioso desde a última leitura.
            if (GetSystemTimes(out long idle, out long kernel, out long user))
            {
                long dIdle = idle - _prevIdle;
                long dTotal = (kernel - _prevKernel) + (user - _prevUser); // kernel já inclui o ocioso
                if (_prevKernel != 0 && dTotal > 0)
                    _lastCpu = Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
                (_prevIdle, _prevKernel, _prevUser) = (idle, kernel, user);
            }

            const double gb = 1024.0 * 1024 * 1024;
            double memTotal = 0, memUsed = 0;
            var mem = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
            {
                memTotal = mem.TotalPhys / gb;
                memUsed = (mem.TotalPhys - mem.AvailPhys) / gb;
            }

            string diskName = "";
            double diskTotal = 0, diskFree = 0;
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
                diskName = drive.Name.TrimEnd('\\');
                diskTotal = drive.TotalSize / gb;
                diskFree = drive.AvailableFreeSpace / gb;
            }
            catch
            {
                // Unidade inacessível: mostra zerado.
            }

            var metrics = new SystemMetrics(_lastCpu, memUsed, memTotal, diskName, diskFree, diskTotal, ReadTemperature());
            if (!includeDetails)
            {
                // Sem alguém olhando, descarta as amostras para a próxima leitura recomeçar limpa.
                _netTimestamp = 0;
                _processTimestamp = 0;
                return metrics;
            }

            (double down, double up) = ReadNetworkSpeed();
            return metrics with
            {
                HasDetails = true,
                DownloadBytesPerSecond = down,
                UploadBytesPerSecond = up,
                TopProcesses = ReadTopProcesses(),
            };
        }
    }

    /// <summary>
    /// Zona térmica ACPI do Windows (sem administrador). Muitas máquinas não a expõem;
    /// nesse caso retorna null e o indicador fica oculto.
    /// </summary>
    private static double? ReadTemperature()
    {
        if (_tempUnavailable) return null;
        try
        {
            if (_tempCounters is null)
            {
                const string category = "Thermal Zone Information";
                var names = new PerformanceCounterCategory(category).GetInstanceNames();
                _tempCounters = Array.ConvertAll(names,
                    name => new PerformanceCounter(category, "High Precision Temperature", name, readOnly: true));
            }

            double max = 0;
            foreach (var counter in _tempCounters)
                max = Math.Max(max, counter.NextValue() / 10.0 - 273.15); // décimos de Kelvin

            if (max > 0 && max < 150) return max;
        }
        catch
        {
            // cai para "indisponível"
        }

        _tempUnavailable = true;
        return null;
    }

    // ---------- Rede ----------

    private static long _netTimestamp, _prevReceived, _prevSent;

    private static (double Down, double Up) ReadNetworkSpeed()
    {
        long received = 0, sent = 0;
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                // Adaptadores virtuais repetem o tráfego do adaptador físico e dobrariam a conta.
                string description = nic.Description;
                if (description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                    || description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase))
                    continue;

                IPInterfaceStatistics stats = nic.GetIPStatistics();
                received += stats.BytesReceived;
                sent += stats.BytesSent;
            }
        }
        catch
        {
            return (0, 0);
        }

        long now = Stopwatch.GetTimestamp();
        double seconds = _netTimestamp == 0 ? 0 : (now - _netTimestamp) / (double)Stopwatch.Frequency;
        double down = seconds > 0 ? Math.Max(0, received - _prevReceived) / seconds : 0;
        double up = seconds > 0 ? Math.Max(0, sent - _prevSent) / seconds : 0;

        (_netTimestamp, _prevReceived, _prevSent) = (now, received, sent);
        return (down, up);
    }

    // ---------- Processos ----------

    private static long _processTimestamp;
    private static Dictionary<int, TimeSpan> _prevProcessCpu = new();
    private static IReadOnlyList<ProcessUsage> _lastTop = Array.Empty<ProcessUsage>();

    /// <summary>Os 3 programas que mais usaram CPU desde a última amostra (agrupados por nome).</summary>
    private static IReadOnlyList<ProcessUsage> ReadTopProcesses()
    {
        long now = Stopwatch.GetTimestamp();
        double seconds = _processTimestamp == 0 ? 0 : (now - _processTimestamp) / (double)Stopwatch.Frequency;
        if (_processTimestamp != 0 && seconds < 1.8) return _lastTop; // varrer processos é caro: no máx. a cada ~2 s

        var current = new Dictionary<int, TimeSpan>();
        var usage = new Dictionary<string, (double Cpu, double Mem)>();

        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == 0) continue; // "Idle"

                TimeSpan cpu = process.TotalProcessorTime; // falha para processos protegidos
                current[process.Id] = cpu;

                double delta = _prevProcessCpu.TryGetValue(process.Id, out TimeSpan before)
                    ? Math.Max(0, (cpu - before).TotalSeconds)
                    : 0;
                usage.TryGetValue(process.ProcessName, out var total);
                usage[process.ProcessName] = (total.Cpu + delta, total.Mem + process.WorkingSet64 / (1024.0 * 1024));
            }
            catch
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        double capacity = seconds * Environment.ProcessorCount;
        _lastTop = usage
            .Select(u => new ProcessUsage(u.Key, capacity > 0 ? 100 * u.Value.Cpu / capacity : 0, u.Value.Mem))
            .OrderByDescending(p => p.CpuPercent)
            .ThenByDescending(p => p.MemoryMb)
            .Take(3)
            .ToList();

        _prevProcessCpu = current;
        _processTimestamp = now;
        return _lastTop;
    }

    // ---------- P/Invoke e COM ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
