using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

internal sealed class SessionStop
{
    private readonly string keyPath;

    internal SessionStop(string keyPath = @"Software\DownloadsOrganizer")
    {
        this.keyPath = keyPath;
    }

    internal bool IsStopped()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(keyPath + @"\Session"))
            return key != null && Equals(key.GetValue("Stopped"), SessionId());
    }

    internal void Stop()
    {
        using (RegistryKey parent = Registry.CurrentUser.CreateSubKey(keyPath))
        using (RegistryKey key = parent.CreateSubKey("Session", RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryOptions.Volatile))
            key.SetValue("Stopped", SessionId());
    }

    internal void Clear()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(keyPath + @"\Session", true))
            if (key != null) key.DeleteValue("Stopped", false);
    }

    private static string SessionId()
    {
        using (var user = WindowsIdentity.GetCurrent())
        {
            const int tokenStatistics = 10;
            TokenStatistics stats;
            int length;
            if (!GetTokenInformation(user.Token, tokenStatistics, out stats, Marshal.SizeOf(typeof(TokenStatistics)), out length))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return stats.AuthenticationId.ToString("X16", CultureInfo.InvariantCulture);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenStatistics
    {
        internal long TokenId, AuthenticationId, ExpirationTime;
        internal uint TokenType, ImpersonationLevel, DynamicCharged, DynamicAvailable, GroupCount, PrivilegeCount;
        internal long ModifiedId;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int kind, out TokenStatistics stats, int capacity, out int length);
}
internal static class InstanceNames
{
    internal static readonly string App = @"Local\" + Environment.UserName + ".DownloadsOrganizer";
    internal static readonly string Show = App + ".Show";
    internal static readonly string Exit = App + ".Exit";
}
