using System.Runtime.InteropServices;

namespace CopyMyICloude;

internal sealed record MediaDetails(int Width, int Height, string Codec, double Rate)
{
    static readonly Guid Video = new("64440491-4C8B-11D1-8B70-080036B11A03"), Image = new("6444048F-4C8B-11D1-8B70-080036B11A03");

    // Te same właściwości pokazuje Eksplorator. Brak odczytu nie wpływa na kopiowanie ani usuwanie.
    internal static MediaDetails? Read(string path)
    {
        IStore? store = null;
        try
        {
            var id = typeof(IStore).GUID;
            if (SHGetPropertyStoreFromParsingName(path, 0, 0, ref id, out store) != 0 || store == null) return null;
            uint width = Number(store, Video, 3), height = Number(store, Video, 4);
            if (width == 0) (width, height) = (Number(store, Image, 3), Number(store, Image, 4));
            return new((int)width, (int)height, CodecName(Number(store, Video, 44)), Number(store, Video, 6) / 1000.0);
        }
        catch (Exception ex) when (ex is COMException or IOException or InvalidCastException or UnauthorizedAccessException) { return null; }
        finally { if (store != null) Marshal.ReleaseComObject(store); }
    }

    internal static string CodecName(uint code)
    {
        if (code == 0) return "";
        string name = new([(char)(code & 255), (char)(code >> 8 & 255), (char)(code >> 16 & 255), (char)(code >> 24)]);
        return name.ToUpperInvariant() switch
        {
            "H264" or "AVC1" => "H.264", "HEVC" or "HVC1" or "HEV1" or "H265" => "HEVC",
            _ => name.All(char.IsAsciiLetterOrDigit) ? name : ""
        };
    }

    static uint Number(IStore store, Guid set, uint id)
    {
        var key = new PropertyId { Set = set, Id = id };
        if (store.GetValue(ref key, out var value) != 0) return 0;
        try { return value.Type == 19 ? value.Number : 0; }
        finally { PropVariantClear(ref value); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct PropertyId { public Guid Set; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct Value { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public uint Number; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyId key);
        [PreserveSig] int GetValue(ref PropertyId key, out Value value);
        [PreserveSig] int SetValue(ref PropertyId key, ref Value value);
        [PreserveSig] int Commit();
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetPropertyStoreFromParsingName(string path, nint context, int flags, ref Guid id, out IStore? store);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref Value value);
}
