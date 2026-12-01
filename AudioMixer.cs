using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DynamicIsland;

public sealed record AppVolume(string Key, string Name, ImageSource? Icon, double Level, bool Muted);

public sealed record MixerSnapshot(double MasterLevel, bool MasterMuted, IReadOnlyList<AppVolume> Apps);

/// <summary>
/// Volume geral e por aplicativo do dispositivo de saída padrão (Core Audio).
/// As sessões de áudio são agrupadas por executável, como no Mixer de Volume do Windows.
/// </summary>
public static class AudioMixer
{
    private const string SystemSoundsKey = "\u0001system";
    private const int MaxApps = 6;

    private sealed record ProcessInfo(string Key, string Name, ImageSource? Icon);

    private static readonly ConcurrentDictionary<uint, ProcessInfo> ProcessCache = new();
    private static readonly object QueueGate = new();
    private static Task _queue = Task.CompletedTask;
    private static Guid _noContext = Guid.Empty;

    // ---------- Leitura ----------

    /// <summary>Chamar fora da thread da interface. Retorna null se não houver saída de áudio.</summary>
    public static MixerSnapshot? GetSnapshot()
    {
        MixerSnapshot? result = null;
        UseDevice(device =>
        {
            float master = 0;
            bool masterMuted = false;
            var endpoint = Activate<SystemInfo.IAudioEndpointVolume>(device);
            try
            {
                endpoint.GetMasterVolumeLevelScalar(out master);
                endpoint.GetMute(out masterMuted);
            }
            finally
            {
                Marshal.ReleaseComObject(endpoint);
            }

            var groups = new Dictionary<string, (ProcessInfo Info, float Level, bool AllMuted)>();
            ForEachSession(device, (info, volume) =>
            {
                volume.GetMasterVolume(out float level);
                volume.GetMute(out bool muted);
                groups[info.Key] = groups.TryGetValue(info.Key, out var existing)
                    ? (existing.Info, Math.Max(existing.Level, level), existing.AllMuted && muted)
                    : (info, level, muted);
            });

            var apps = groups.Values
                .OrderBy(g => g.Info.Key == SystemSoundsKey)          // sons do sistema por último
                .ThenBy(g => g.Info.Name, StringComparer.CurrentCultureIgnoreCase)
                .Take(MaxApps)
                .Select(g => new AppVolume(g.Info.Key, g.Info.Name, g.Info.Icon, g.Level, g.AllMuted))
                .ToList();

            result = new MixerSnapshot(master, masterMuted, apps);
        });
        return result;
    }

    // ---------- Escrita (enfileirada em ordem, fora da thread da interface) ----------

    public static void SetMaster(double level) => Enqueue(() => UseEndpoint(e =>
        e.SetMasterVolumeLevelScalar((float)Math.Clamp(level, 0, 1), ref _noContext)));

    public static void SetMasterMute(bool mute) => Enqueue(() => UseEndpoint(e => e.SetMute(mute, ref _noContext)));

    public static void SetApp(string key, double level) => Enqueue(() => UseDevice(device =>
        ForEachSession(device, (info, volume) =>
        {
            if (info.Key == key) volume.SetMasterVolume((float)Math.Clamp(level, 0, 1), ref _noContext);
        })));

    public static void SetAppMute(string key, bool mute) => Enqueue(() => UseDevice(device =>
        ForEachSession(device, (info, volume) =>
        {
            if (info.Key == key) volume.SetMute(mute, ref _noContext);
        })));

    private static void Enqueue(Action action)
    {
        lock (QueueGate)
        {
            _queue = _queue.ContinueWith(_ => action(), TaskScheduler.Default);
        }
    }

    // ---------- Infraestrutura COM ----------

    private static void UseDevice(Action<SystemInfo.IMMDevice> action)
    {
        SystemInfo.IMMDeviceEnumerator? enumerator = null;
        SystemInfo.IMMDevice? device = null;
        try
        {
            enumerator = (SystemInfo.IMMDeviceEnumerator)new SystemInfo.MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out device) == 0 && device is not null)
                action(device);
        }
        catch
        {
            // Dispositivo removido no meio da operação etc.: ignora esta rodada.
        }
        finally
        {
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private static void UseEndpoint(Action<SystemInfo.IAudioEndpointVolume> action) => UseDevice(device =>
    {
        var endpoint = Activate<SystemInfo.IAudioEndpointVolume>(device);
        try { action(endpoint); }
        finally { Marshal.ReleaseComObject(endpoint); }
    });

    private static T Activate<T>(SystemInfo.IMMDevice device) where T : class
    {
        Guid iid = typeof(T).GUID;
        Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object? instance));
        return (T)instance!;
    }

    private static void ForEachSession(SystemInfo.IMMDevice device, Action<ProcessInfo, ISimpleAudioVolume> action)
    {
        var manager = Activate<IAudioSessionManager2>(device);
        IAudioSessionEnumerator? sessions = null;
        try
        {
            Marshal.ThrowExceptionForHR(manager.GetSessionEnumerator(out sessions));
            sessions.GetCount(out int count);

            for (int i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out object? session) != 0 || session is null) continue;
                try
                {
                    var control = (IAudioSessionControl2)session;
                    control.GetState(out int state);
                    if (state == 2 /* expirada */) continue;

                    ProcessInfo? info;
                    if (control.IsSystemSoundsSession() == 0)
                    {
                        info = new ProcessInfo(SystemSoundsKey, "Sons do sistema", null);
                    }
                    else
                    {
                        control.GetProcessId(out uint pid);
                        info = Describe(pid);
                    }

                    if (info is not null) action(info, (ISimpleAudioVolume)session);
                }
                catch
                {
                    // Sessão encerrada durante a leitura: pula.
                }
                finally
                {
                    Marshal.ReleaseComObject(session);
                }
            }
        }
        finally
        {
            if (sessions is not null) Marshal.ReleaseComObject(sessions);
            Marshal.ReleaseComObject(manager);
        }
    }

    private static ProcessInfo? Describe(uint pid)
    {
        if (ProcessCache.TryGetValue(pid, out var cached)) return cached;

        try
        {
            using var process = Process.GetProcessById((int)pid);
            string key = process.ProcessName.ToLowerInvariant();
            string name = process.ProcessName;
            ImageSource? icon = null;

            try
            {
                // Falha para processos elevados/protegidos; nesse caso fica o nome do processo e sem ícone.
                string? path = process.MainModule?.FileName;
                if (path is not null)
                {
                    string? description = FileVersionInfo.GetVersionInfo(path).FileDescription;
                    if (!string.IsNullOrWhiteSpace(description)) name = description;

                    using var raw = System.Drawing.Icon.ExtractAssociatedIcon(path);
                    if (raw is not null)
                    {
                        var bitmap = Imaging.CreateBitmapSourceFromHIcon(
                            raw.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        bitmap.Freeze();
                        icon = bitmap;
                    }
                }
            }
            catch
            {
            }

            var info = new ProcessInfo(key, name, icon);
            ProcessCache[pid] = info;
            return info;
        }
        catch
        {
            return null; // processo já encerrou
        }
    }

    // A ordem dos métodos espelha a vtable COM; os não usados ficam como marcadores.

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator enumerator);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object? session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, ref Guid context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid param);
        [PreserveSig] int SetGroupingParam(ref Guid param, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notifications);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
