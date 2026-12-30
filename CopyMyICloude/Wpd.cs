using System.Runtime.InteropServices;
using System.Text;

namespace CopyMyICloude;

// Rozkład metod według PortableDeviceApi.h i PortableDeviceTypes.h.
// Nieużywane metody zachowują miejsca w tablicach interfejsów COM.
internal static class Wpd
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Key(Guid format, uint id)
    {
        public Guid Format = format;
        public uint Id = id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct Variant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Pointer;
        [FieldOffset(8)] public double Date;
    }
    [DllImport("ole32.dll")] internal static extern int PropVariantClear(ref Variant value);
    internal static T Make<T>(string id) => (T)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(id), true)!)!;
    internal static void Free(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    [ComImport, Guid("A1567595-4C2F-4574-A6FA-ECEF917B9A40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IManager
    {
        void Devices([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex=1)] nint[]? ids, ref uint count);
        void Refresh();
        void FriendlyName([MarshalAs(UnmanagedType.LPWStr)] string id, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder? name, ref uint count);
    }

    [ComImport, Guid("625E2DF8-6392-4CF0-9AD1-3CFA5F17775C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDevice
    {
        void Open([MarshalAs(UnmanagedType.LPWStr)] string id, IValues options);
        void SendCommand();
        void Content(out IContent content);
        void Capabilities();
        void Cancel();
        void Close();
    }

    [ComImport, Guid("6A96ED84-7C73-4480-9938-BF5AF477D426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IContent
    {
        void EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parent, nint filter, out IIds ids);
        void Properties(out IProperties properties);
        void Transfer(out IResources resources);
        void CreateObjectWithPropertiesOnly();
        void CreateObjectWithPropertiesAndData();
        [PreserveSig] int Delete(uint options, IVariants ids, nint results);
    }

    [ComImport, Guid("10ECE955-CF41-4728-BFA0-41EEDF1BBF19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IIds
    {
        [PreserveSig] int Next(uint count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex=0)] nint[] ids, out uint fetched);
    }

    [ComImport, Guid("7F6D695C-03DF-4439-A809-59266BEEE3A6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IProperties
    {
        void GetSupportedProperties();
        void GetPropertyAttributes();
        void GetValues([MarshalAs(UnmanagedType.LPWStr)] string id, IKeys keys, out IValues values);
    }

    [ComImport, Guid("FD8878AC-D841-4D17-891C-E6829CDB6934"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IResources
    {
        void GetSupportedResources();
        void GetResourceAttributes();
        void GetStream([MarshalAs(UnmanagedType.LPWStr)] string id, in Key key, uint mode, ref uint optimal, out IStream stream);
    }

    [ComImport, Guid("0000000C-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IStream
    {
        [PreserveSig] int Read(nint data, uint length, out uint read);
    }

    [ComImport, Guid("DADA2357-E0AD-492E-98DB-DD61C53BA353"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IKeys
    {
        void GetCount(out uint count);
        void GetAt();
        void Add(in Key key);
    }

    [ComImport, Guid("89B2E422-4F1B-4316-BCEF-A44AFEA83EB3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IVariants
    {
        void GetCount(out uint count);
        void GetAt();
        void Add(in Variant value);
    }

    [ComImport, Guid("6848F6F2-3155-4F86-B6F5-263EEEAB3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IValues
    {
        void GetCount();
        void GetAt();
        void SetValue();
        [PreserveSig] int Value(in Key key, out Variant value);
        void SetString(in Key key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int String(in Key key, [MarshalAs(UnmanagedType.LPWStr)] out string? value);
        void SetUInt(in Key key, uint value);
        void GetUInt();
        void SetInt();
        void GetInt();
        void SetULong();
        [PreserveSig] int ULong(in Key key, out ulong value);
        void SetLong();
        void GetLong();
        void SetFloat();
        void GetFloat();
        void SetError();
        void GetError();
        void SetKey();
        void GetKey();
        void SetBool();
        void GetBool();
        void SetUnknown();
        void GetUnknown();
        void SetGuid();
        [PreserveSig] int GuidValue(in Key key, out Guid value);
    }
}
