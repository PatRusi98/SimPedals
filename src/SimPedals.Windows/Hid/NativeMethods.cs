using System.Runtime.InteropServices;

namespace SimPedals.Windows.Hid;

/// <summary>
/// Hand-written P/Invoke for SetupAPI device-interface enumeration. CsWin32 refuses to generate these for AnyCPU
/// (PInvoke005: SetupAPI structs are packed differently on x86), so they are declared here with layouts valid on
/// x86, x64 and ARM64; everything else comes from CsWin32 (<c>NativeMethods.txt</c>).
/// </summary>
internal static partial class NativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public nuint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public nuint Reserved;
    }

    /// <summary><c>cbSize</c> of <c>SP_DEVICE_INTERFACE_DETAIL_DATA_W</c> (pack 1 on x86, pack 8 elsewhere).</summary>
    internal static uint InterfaceDetailDataSize => IntPtr.Size == 8 ? 8u : 6u;

    /// <summary>Offset of <c>DevicePath</c> in <c>SP_DEVICE_INTERFACE_DETAIL_DATA_W</c>.</summary>
    internal const int InterfaceDetailPathOffset = 4;

    [LibraryImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetupDiEnumDeviceInterfaces(
        SafeHandle deviceInfoSet, nint deviceInfoData, in Guid interfaceClassGuid, uint memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool SetupDiGetDeviceInterfaceDetail(
        SafeHandle deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, void* deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize, out uint requiredSize, ref SP_DEVINFO_DATA deviceInfoData);
}
