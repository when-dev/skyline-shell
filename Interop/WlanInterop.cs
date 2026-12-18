using System.Runtime.InteropServices;

namespace SkylineShell.Interop;

internal static class Wlan
{
    public const uint WLAN_NOTIFICATION_SOURCE_ACM = 0x00000008;
    public const uint WLAN_NOTIFICATION_SOURCE_MSM = 0x00000010;

    // wlan_notification_acm
    public const uint AcmScanComplete = 7;
    public const uint AcmScanFail = 8;
    public const uint AcmConnectionComplete = 10;
    public const uint AcmInterfaceArrival = 13;
    public const uint AcmInterfaceRemoval = 14;
    public const uint AcmDisconnected = 21;

    // wlan_notification_msm
    public const uint MsmConnected = 4;
    public const uint MsmRadioStateChange = 7;
    public const uint MsmSignalQualityChange = 8;
    public const uint MsmDisconnected = 10;

    // WLAN_INTF_OPCODE
    public const int OpcodeRadioState = 4;
    public const int OpcodeCurrentConnection = 7;

    public const uint WLAN_AVAILABLE_NETWORK_CONNECTED = 0x1;
    public const uint WLAN_AVAILABLE_NETWORK_HAS_PROFILE = 0x2;

    public const int ERROR_ACCESS_DENIED = 5;

    [StructLayout(LayoutKind.Sequential)]
    public struct WLAN_NOTIFICATION_DATA
    {
        public uint NotificationSource;
        public uint NotificationCode;
        public Guid InterfaceGuid;
        public uint DataSize;
        public IntPtr Data;
    }

    public delegate void WLAN_NOTIFICATION_CALLBACK(ref WLAN_NOTIFICATION_DATA data, IntPtr context);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WLAN_INTERFACE_INFO
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Description;
        public int State;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DOT11_SSID
    {
        public uint Length;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] Ssid;

        public readonly string ToText() =>
            Ssid is null ? "" : System.Text.Encoding.UTF8.GetString(Ssid, 0, (int)Math.Min(Length, 32u));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WLAN_AVAILABLE_NETWORK
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string ProfileName;
        public DOT11_SSID Ssid;
        public int BssType;
        public uint NumberOfBssids;
        public int NetworkConnectable;
        public uint NotConnectableReason;
        public uint NumberOfPhyTypes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public int[] PhyTypes;
        public int MorePhyTypes;
        public uint SignalQuality;
        public int SecurityEnabled;
        public int DefaultAuthAlgorithm;
        public int DefaultCipherAlgorithm;
        public uint Flags;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WLAN_ASSOCIATION_ATTRIBUTES
    {
        public DOT11_SSID Ssid;
        public int BssType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public byte[] Bssid;
        public int PhyType;
        public uint PhyIndex;
        public uint SignalQuality;
        public uint RxRate;
        public uint TxRate;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WLAN_CONNECTION_ATTRIBUTES
    {
        public int State;
        public int ConnectionMode;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string ProfileName;
        public WLAN_ASSOCIATION_ATTRIBUTES Association;
        // WLAN_SECURITY_ATTRIBUTES follows; not needed.
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WLAN_CONNECTION_PARAMETERS
    {
        public int ConnectionMode; // wlan_connection_mode_profile = 0
        [MarshalAs(UnmanagedType.LPWStr)]
        public string Profile;
        public IntPtr Ssid;
        public IntPtr DesiredBssidList;
        public int BssType; // dot11_BSS_type_infrastructure = 1
        public uint Flags;
    }

    [DllImport("wlanapi.dll")]
    public static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);

    [DllImport("wlanapi.dll")]
    public static extern int WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    public static extern int WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);

    [DllImport("wlanapi.dll")]
    public static extern int WlanRegisterNotification(IntPtr clientHandle, uint notifSource, bool ignoreDuplicate,
        WLAN_NOTIFICATION_CALLBACK? callback, IntPtr context, IntPtr reserved, out uint prevNotifSource);

    [DllImport("wlanapi.dll")]
    public static extern int WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, IntPtr reserved,
        out uint dataSize, out IntPtr data, out int opcodeValueType);

    [DllImport("wlanapi.dll")]
    public static extern int WlanScan(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr ssid, IntPtr ieData, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    public static extern int WlanGetAvailableNetworkList(IntPtr clientHandle, ref Guid interfaceGuid, uint flags, IntPtr reserved, out IntPtr list);

    [DllImport("wlanapi.dll")]
    public static extern int WlanConnect(IntPtr clientHandle, ref Guid interfaceGuid, ref WLAN_CONNECTION_PARAMETERS parameters, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    public static extern int WlanDisconnect(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    public static extern void WlanFreeMemory(IntPtr memory);
}
