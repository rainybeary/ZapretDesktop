using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace ZapretGUI.Services;

public static class ProcessOwnershipHelper
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int AF_INET = 2;
    private const int AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_LISTENER = 3;
    private const uint MIB_TCP_STATE_LISTEN = 2;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint processAccess, bool bInheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(
        IntPtr hProcess,
        uint dwFlags,
        [Out] StringBuilder lpExeName,
        ref uint lpdwSize);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref uint pdwSize,
        bool bOrder,
        int ulAf,
        int tableClass,
        uint reserved);

    public static bool IsCurrentUserAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            string normA = Path.GetFullPath(a.Trim().Trim('"'));
            string normB = Path.GetFullPath(b.Trim().Trim('"'));
            return string.Equals(normA, normB, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static string? GetProcessExecutablePath(int pid)
    {
        if (pid <= 0) return null;
        IntPtr hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess == IntPtr.Zero) return null;

        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            if (QueryFullProcessImageNameW(hProcess, 0, sb, ref size))
            {
                return sb.ToString();
            }
        }
        catch
        {
            // Ignore failure
        }
        finally
        {
            CloseHandle(hProcess);
        }

        return null;
    }

    public static bool IsLoopbackOrAny(IPAddress addr)
    {
        if (addr == null) return false;
        return IPAddress.IsLoopback(addr) || addr.Equals(IPAddress.Any) || addr.Equals(IPAddress.IPv6Any);
    }

    public static List<(int Pid, IPAddress LocalAddress)> GetTcpListenersOnPort(int port)
    {
        var result = new List<(int Pid, IPAddress LocalAddress)>();

        // IPv4 Listeners
        GetTcp4Listeners(port, result);

        // IPv6 Listeners
        GetTcp6Listeners(port, result);

        return result;
    }

    private static void GetTcp4Listeners(int port, List<(int Pid, IPAddress LocalAddress)> result)
    {
        uint size = 0;
        _ = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
        if (size == 0) return;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            uint ret = GetExtendedTcpTable(buffer, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
            if (ret == 0)
            {
                int numEntries = Marshal.ReadInt32(buffer);
                IntPtr rowPtr = IntPtr.Add(buffer, 4);
                // MIB_TCPROW_OWNER_PID struct:
                // DWORD dwState (4)
                // DWORD dwLocalAddr (4)
                // DWORD dwLocalPort (4)
                // DWORD dwRemoteAddr (4)
                // DWORD dwRemotePort (4)
                // DWORD dwOwningPid (4)
                // Total size: 24 bytes
                int rowSize = 24;
                for (int i = 0; i < numEntries; i++)
                {
                    uint state = (uint)Marshal.ReadInt32(rowPtr, 0);
                    uint localAddrRaw = (uint)Marshal.ReadInt32(rowPtr, 4);
                    int localPortRaw = Marshal.ReadInt32(rowPtr, 8);
                    int pid = Marshal.ReadInt32(rowPtr, 20);

                    int localPort = ((localPortRaw & 0xFF) << 8) | ((localPortRaw >> 8) & 0xFF);
                    if (state == MIB_TCP_STATE_LISTEN && localPort == port)
                    {
                        var ipAddr = new IPAddress(BitConverter.GetBytes(localAddrRaw));
                        result.Add((pid, ipAddr));
                    }

                    rowPtr = IntPtr.Add(rowPtr, rowSize);
                }
            }
        }
        catch
        {
            // Fallback: ignore
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void GetTcp6Listeners(int port, List<(int Pid, IPAddress LocalAddress)> result)
    {
        uint size = 0;
        _ = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_LISTENER, 0);
        if (size == 0) return;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            uint ret = GetExtendedTcpTable(buffer, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_LISTENER, 0);
            if (ret == 0)
            {
                int numEntries = Marshal.ReadInt32(buffer);
                IntPtr rowPtr = IntPtr.Add(buffer, 4);
                // MIB_TCP6ROW_OWNER_PID struct:
                // UCHAR ucLocalAddr[16] (16)
                // DWORD dwLocalScopeId (4)
                // DWORD dwLocalPort (4)
                // UCHAR ucRemoteAddr[16] (16)
                // DWORD dwRemoteScopeId (4)
                // DWORD dwRemotePort (4)
                // DWORD dwState (4)
                // DWORD dwOwningPid (4)
                // Total size: 56 bytes
                int rowSize = 56;
                byte[] ipBytes = new byte[16];

                for (int i = 0; i < numEntries; i++)
                {
                    int localPortRaw = Marshal.ReadInt32(rowPtr, 20);
                    uint state = (uint)Marshal.ReadInt32(rowPtr, 48);
                    int pid = Marshal.ReadInt32(rowPtr, 52);

                    int localPort = ((localPortRaw & 0xFF) << 8) | ((localPortRaw >> 8) & 0xFF);
                    if (state == MIB_TCP_STATE_LISTEN && localPort == port)
                    {
                        Marshal.Copy(rowPtr, ipBytes, 0, 16);
                        uint scopeId = (uint)Marshal.ReadInt32(rowPtr, 16);
                        var ipAddr = new IPAddress(ipBytes, scopeId);
                        result.Add((pid, ipAddr));
                    }

                    rowPtr = IntPtr.Add(rowPtr, rowSize);
                }
            }
        }
        catch
        {
            // Fallback: ignore
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
