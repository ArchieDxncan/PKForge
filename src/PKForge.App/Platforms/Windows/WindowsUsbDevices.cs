using System.Runtime.InteropServices;
using Microsoft.Win32;
using PKForge.App.Services;

namespace PKForge.App.Platforms.Windows;

/// <summary>One USB device that could be the adapter: its VID:PID, name, and the driver Windows runs on it.</summary>
public sealed record UsbAdapter(string UsbId, string Name, string Driver, bool NetworkAdapter)
{
    /// <summary>On a driver Zadig installs, which ldnd needs.</summary>
    public bool OnZadigDriver => Driver.ToLowerInvariant() is "winusb" or "libusbk" or "libusb0";

    /// <summary>Looks like a Wi-Fi adapter: Windows calls it one, or its name or chip maker says so.</summary>
    public bool LooksLikeWifi
    {
        get
        {
            var name = Name.ToLowerInvariant();
            if (NetworkAdapter || name.Contains("802.11") || name.Contains("wlan") || name.Contains("wi-fi") || name.Contains("wifi") || name.Contains("wireless"))
                return true;
            return WifiVendors.Contains(UsbId[..4]) && !name.Contains("bluetooth") && !name.Contains("audio") && !name.Contains("led");
        }
    }

    /// <summary>Wi-Fi chip and adapter makers: Realtek, MediaTek, Ralink, Atheros, TP-Link, ALFA, Netgear, ASUS, D-Link.</summary>
    private static readonly HashSet<string> WifiVendors = ["0BDA", "0E8D", "148F", "0CF3", "2357", "0E66", "0846", "0B05", "2001", "7392"];
}

/// <summary>
/// The USB devices plugged in now that ldnd could open: those on a driver Zadig installs (WinUSB, libusbK,
/// libusb0), and network adapters still on their Windows driver (which Zadig still has to replace). Read from
/// the registry's device list (<c>HKLM\SYSTEM\CurrentControlSet\Enum\USB</c>); a device that isn't plugged in
/// is left out.
/// </summary>
public static class WindowsUsbDevices
{
    private const string NetworkClass = "{4d36e972-e325-11ce-bfc1-08002be10318}";

    public static IReadOnlyList<UsbAdapter> List()
    {
        var found = new Dictionary<string, UsbAdapter>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            if (usb is null) return [];
            foreach (var hardware in usb.GetSubKeyNames())
            {
                if (UsbIdOf(hardware) is not { } usbId) continue;
                using var device = usb.OpenSubKey(hardware);
                if (device is null) continue;
                foreach (var instance in device.GetSubKeyNames())
                {
                    using var key = device.OpenSubKey(instance);
                    if (key is null) continue;
                    var driver = key.GetValue("Service") as string ?? "";
                    var network = string.Equals(key.GetValue("ClassGUID") as string, NetworkClass, StringComparison.OrdinalIgnoreCase);
                    var adapter = new UsbAdapter(usbId, Describe(key.GetValue("FriendlyName") as string ?? key.GetValue("DeviceDesc") as string) is { Length: > 0 } name ? name : usbId, driver, network);
                    if (!adapter.OnZadigDriver && !network) continue;
                    if (!Present($@"USB\{hardware}\{instance}")) continue;
                    if (!found.TryGetValue(usbId, out var known) || (adapter.OnZadigDriver && !known.OnZadigDriver)) found[usbId] = adapter;
                }
            }
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Warn("ldnd", $"The USB device list could not be read: {error.Message}");
        }
        return [.. found.Values.OrderBy(d => !d.OnZadigDriver).ThenBy(d => !d.LooksLikeWifi).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary><c>VID_0BDA&amp;PID_C820&amp;MI_02</c> → <c>0BDA:C820</c>.</summary>
    private static string? UsbIdOf(string hardware)
    {
        var upper = hardware.ToUpperInvariant();
        var vid = upper.IndexOf("VID_", StringComparison.Ordinal);
        var pid = upper.IndexOf("PID_", StringComparison.Ordinal);
        if (vid < 0 || pid < 0 || vid + 8 > upper.Length || pid + 8 > upper.Length) return null;
        return PKForge.Domain.LdndSetup.NormalUsbId($"{upper.Substring(vid + 4, 4)}:{upper.Substring(pid + 4, 4)}") is { Length: > 0 } id ? id : null;
    }

    /// <summary><c>@oem12.inf,%desc%;Realtek 8812BU</c> → <c>Realtek 8812BU</c>.</summary>
    private static string Describe(string? value) => string.IsNullOrEmpty(value) ? "" : value[(value.LastIndexOf(';') + 1)..].Trim();

    private static bool Present(string instance)
    {
        try { return LocateDevNode(out _, instance, 0) == 0; }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return true; }
    }

    // DllImport, not LibraryImport: the generated marshalling needs unsafe code, which this project doesn't allow.
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int LocateDevNode(out uint devInst, string deviceId, uint flags);
}
