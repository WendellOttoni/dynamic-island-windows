using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DynamicIsland;

public sealed record SystemMetrics(
    double CpuPercent,
    double MemUsedGb, double MemTotalGb,
    string DiskName, double DiskFreeGb, double DiskTotalGb,
    double? TemperatureC);

/// <summary>Leituras rápidas do sistema: bateria e volume principal.</summary>
public static class SystemInfo
{
    /// <summary>Retorna null quando o computador não tem bateria.</summary>
    public static (int Percent, bool Charging)? GetBattery()
    {
        var status = SystemInformation.PowerStatus;
        if (status.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery)
            || status.BatteryChargeStatus == BatteryChargeStatus.Unknown
            || status.BatteryLifePercent > 1f)
            return null;

        int percent = (int)Math.Round(status.BatteryLifePercent * 100);
        bool charging = status.PowerLineStatus == PowerLineStatus.Online;
        return (percent, charging);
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

    public static SystemMetrics GetMetrics()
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

            return new SystemMetrics(_lastCpu, memUsed, memTotal, diskName, diskFree, diskTotal, ReadTemperature());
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
