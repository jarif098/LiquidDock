using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace LiquidDock.Services;

public sealed class SystemStatsService
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;

        public ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    private ulong _prevIdle;
    private ulong _prevTotal;
    private bool _hasBaseline;

    public double CpuPercent { get; private set; }
    public int RamPercent { get; private set; }
    public double UsedRamGb { get; private set; }
    public double TotalRamGb { get; private set; }

    public static bool HasSystemBattery()
    {
        try
        {
            return System.Windows.Forms.SystemInformation.PowerStatus.BatteryChargeStatus !=
                   System.Windows.Forms.BatteryChargeStatus.NoSystemBattery;
        }
        catch
        {
            return false;
        }
    }

    public static string GetPrimaryNetworkName()
    {
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable())
                return "Offline";

            var active = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n =>
                    n.OperationalStatus == OperationalStatus.Up &&
                    n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                    n.NetworkInterfaceType != NetworkInterfaceType.Tunnel);

            if (active == null) return "Connected";
            return active.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                ? (string.IsNullOrWhiteSpace(active.Name) ? "Wi-Fi" : active.Name)
                : "Ethernet";
        }
        catch
        {
            return NetworkInterface.GetIsNetworkAvailable() ? "Connected" : "Offline";
        }
    }

    public void Sample()
    {
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
            {
                RamPercent = (int)mem.dwMemoryLoad;
                TotalRamGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                UsedRamGb = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
            }

            if (GetSystemTimes(out FILETIME idleFt, out FILETIME kernelFt, out FILETIME userFt))
            {
                ulong idle = idleFt.ToUInt64();
                ulong total = kernelFt.ToUInt64() + userFt.ToUInt64();

                if (_hasBaseline)
                {
                    ulong deltaTotal = total - _prevTotal;
                    ulong deltaIdle = idle - _prevIdle;
                    if (deltaTotal > 0)
                    {
                        double busy = 100.0 * (1.0 - (double)deltaIdle / deltaTotal);
                        CpuPercent = Math.Clamp(busy, 0.0, 100.0);
                    }
                }
                _prevIdle = idle;
                _prevTotal = total;
                _hasBaseline = true;
            }
        }
        catch
        {
            // Ignore transient counters
        }
    }
}
