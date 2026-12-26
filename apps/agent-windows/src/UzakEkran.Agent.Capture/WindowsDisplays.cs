using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Capture;

/// <summary>
/// The screens of the Windows desktop as the user knows them. Cheap enough to ask twice a second:
/// the monitors' names, the slow part, are read again only when the screens change.
/// </summary>
internal sealed class WindowsDisplays
{
    private readonly object _lock = new();
    private string _namedFor = string.Empty;
    private Dictionary<string, (string Name, bool BuiltIn)> _names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The screens in the order of <see cref="DisplaySelection.InOrder"/>, in desktop pixels. The
    /// id is the device name (<c>\\.\DISPLAY1</c>), which DXGI gives its outputs too. Empty when
    /// Windows does not tell.
    /// </summary>
    public IReadOnlyList<DisplayInfo> List()
    {
        lock (_lock)
        {
            var found = Monitors();
            // The size too: another monitor in the same socket keeps the device name.
            var key = string.Join('|', found.Select(d => $"{d.Id} {d.Width}x{d.Height}"));
            if (key != _namedFor)
            {
                _names = Names();
                _namedFor = key;
            }
            for (var i = 0; i < found.Count; i++)
            {
                if (_names.TryGetValue(found[i].Id, out var name))
                {
                    found[i] = found[i] with { Name = name.Name, IsBuiltIn = name.BuiltIn };
                }
            }
            return DisplaySelection.InOrder(found, d => d.Bounds);
        }
    }

    private static List<DisplayInfo> Monitors()
    {
        var found = new List<DisplayInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var bounds = new RectInt32
                {
                    X = info.rcMonitor.Left,
                    Y = info.rcMonitor.Top,
                    Width = info.rcMonitor.Right - info.rcMonitor.Left,
                    Height = info.rcMonitor.Bottom - info.rcMonitor.Top,
                };
                found.Add(new DisplayInfo
                {
                    Id = info.szDevice,
                    Name = string.Empty,
                    Bounds = bounds,
                    Width = bounds.Width,
                    Height = bounds.Height,
                    DpiScale = 1.0f,
                    IsPrimary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                });
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>The monitors' own names ("DELL U2419H") by device name; empty when Windows does not tell.</summary>
    private static unsafe Dictionary<string, (string, bool)> Names()
    {
        var names = new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase);
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) != 0) return names;
        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new byte[modeCount * DisplayConfigModeInfoSize];
        fixed (DISPLAYCONFIG_PATH_INFO* pathInfos = paths)
        fixed (byte* modeInfos = modes)
        {
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, pathInfos, ref modeCount, modeInfos, IntPtr.Zero) != 0) return names;
        }

        foreach (var path in paths.Take((int)pathCount))
        {
            var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                    size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME),
                    adapterId = path.sourceAdapterId,
                    id = path.sourceId,
                },
            };
            var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                    size = (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME),
                    adapterId = path.targetAdapterId,
                    id = path.targetId,
                },
            };
            if (DisplayConfigGetDeviceInfo(&source) != 0 || DisplayConfigGetDeviceInfo(&target) != 0) continue;
            // Two monitors that show the same picture are one screen: the first one names it.
            names.TryAdd(new string(source.viewGdiDeviceName), (new string(target.monitorFriendlyDeviceName).Trim(), IsBuiltIn(target.outputTechnology)));
        }
        return names;
    }

    /// <summary>A laptop's own screen (DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY).</summary>
    internal static bool IsBuiltIn(uint outputTechnology) => outputTechnology is
        0x80000000 or // INTERNAL
        6 or          // LVDS
        11 or         // DISPLAYPORT_EMBEDDED
        13;           // UDI_EMBEDDED

    private const int MONITORINFOF_PRIMARY = 1;
    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    private const int DisplayConfigModeInfoSize = 64;

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    // wingdi.h. LUIDs are two 32-bit halves: as one long they would move the fields after them.
    [StructLayout(LayoutKind.Sequential)]
    internal struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_PATH_INFO
    {
        public LUID sourceAdapterId;
        public uint sourceId;
        public uint sourceModeInfoIdx;
        public uint sourceStatusFlags;
        public LUID targetAdapterId;
        public uint targetId;
        public uint targetModeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public uint refreshRateNumerator;
        public uint refreshRateDenominator;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint targetStatusFlags;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public fixed char viewGdiDeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        public fixed char monitorFriendlyDeviceName[64];
        public fixed char monitorDevicePath[128];
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll")]
    private static extern unsafe int QueryDisplayConfig(uint flags, ref uint pathCount, DISPLAYCONFIG_PATH_INFO* paths,
        ref uint modeCount, byte* modes, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern unsafe int DisplayConfigGetDeviceInfo(void* request);
}
