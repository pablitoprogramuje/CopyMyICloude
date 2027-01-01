using System.Runtime.InteropServices;
using System.Text;
using static CopyMyICloude.Wpd;

namespace CopyMyICloude;

internal sealed class Phone : ISource
{
    static Key Property(uint id) => new(new("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C"), id);
    static Key Client(uint id) => new(new("204D9F0C-2292-4080-9F42-40664E70F859"), id);
    static Key StorageKey(uint id) => new(new("01A3057A-74D6-4E80-BEA7-DC4C212CE50A"), id);
    static readonly Key Resource = new(new("E81E79BE-34F0-41BF-B53F-F1A06AE87842"), 0);
    static readonly Guid Storage = new("99ED0160-17FF-4C44-9D98-1D7A6F941921");
    static readonly Guid Folder = new("27E2E392-A111-48E0-AB0C-E17705A05F85");
    readonly IDevice device = Make<IDevice>("F7C0039A-4762-488A-B4B3-760EF9A1BA9B");
    readonly IKeys keys = Make<IKeys>("DE2D022D-2480-43BE-97F0-D1FA2CF98F4F");
    readonly IKeys capacityKeys = Make<IKeys>("DE2D022D-2480-43BE-97F0-D1FA2CF98F4F");
    string? storageId;
    readonly IContent content;
    readonly IProperties properties;
    readonly IResources resources;
    bool closed;
    public string? Root => null;
    public string Key { get; }

    internal static string[] Detect()
    {
        var manager = Make<IManager>("0AF10CEC-2ECD-4B92-9581-34F6AE0637F3");
        try
        {
            manager.Refresh();
            uint count = 0;
            manager.Devices(null, ref count);
            if (count == 0) return [];
            var list = new nint[count];
            List<string> found = [];
            try
            {
                manager.Devices(list, ref count);
                foreach (var pointer in list)
                {
                    if (pointer == 0) continue;
                    string id = Marshal.PtrToStringUni(pointer)!;
                    uint capacity = 512;
                    var name = new StringBuilder((int)capacity);
                    try { manager.FriendlyName(id, name, ref capacity); } catch (COMException) { }
                    if (id.Contains("vid_05ac", StringComparison.OrdinalIgnoreCase) ||
                        name.ToString().Contains("iPhone", StringComparison.OrdinalIgnoreCase))
                        found.Add(id);
                }
            }
            finally { foreach (var p in list) Marshal.FreeCoTaskMem(p); }
            return found.ToArray();
        }
        finally { Free(manager); }
    }

    internal static Phone Connect()
    {
        string[] ids = Detect();
        if (ids.Length == 0) throw new IOException("Nie wykryto iPhone’a. Podłącz go kablem do transmisji danych, odblokuj i stuknij „Zaufaj”. Sprawdź aplikację Urządzenia Apple.");
        if (ids.Length > 1) throw new IOException("Podłącz tylko jeden telefon, aby wykluczyć pomyłkę przy wyborze urządzenia.");
        return new(ids[0]);
    }

    internal static void TestInterop()
    {
        var values = Make<IValues>("0C15D503-D017-47CE-9016-7B3F978721CC");
        var bag = Make<IKeys>("DE2D022D-2480-43BE-97F0-D1FA2CF98F4F");
        try
        {
            values.SetString(Property(12), "próba.heic");
            values.SetUInt(Client(3), 1);
            bag.Add(Property(12));
            bag.GetCount(out uint count);
            if (count != 1 || Text(values, 12) != "próba.heic" || Text(values, 5) != null)
                throw new IOException("Niezgodność interfejsu WPD.");
            WithObject("test", ids => { ids.GetCount(out uint n); if (n != 1) throw new IOException(); });
        }
        finally { Free(bag); Free(values); }
    }

    private Phone(string id)
    {
        Key = id;
        var options = Make<IValues>("0C15D503-D017-47CE-9016-7B3F978721CC");
        try
        {
            options.SetString(Client(2), "CopyMyICloude");
            options.SetUInt(Client(3), 1);
            options.SetUInt(Client(4), 0);
            options.SetUInt(Client(5), 0);
            try { device.Open(id, options); }
            catch (UnauthorizedAccessException)
            {
                options.SetUInt(Client(9), 0x80000000);
                device.Open(id, options);
            }
            device.Content(out content);
            content.Properties(out properties);
            content.Transfer(out resources);
            foreach (uint number in new uint[] { 4, 5, 7, 11, 12, 19 }) keys.Add(Property(number));
            capacityKeys.Add(StorageKey(4));
            capacityKeys.Add(StorageKey(5));
        }
        catch { Dispose(); throw; }
        finally { Free(options); }
    }

    static string? Text(IValues values, uint key) => values.String(Property(key), out string? s) == 0 ? s : null;
    static DateTime? Timestamp(IValues values)
    {
        if (values.Value(Property(19), out var value) < 0) return null;
        try { return value.Type == 7 ? DateTime.FromOADate(value.Date).ToUniversalTime() : null; }
        catch (ArgumentException) { return null; }
        finally { PropVariantClear(ref value); }
    }

    Entry Describe(string id, string parent, out bool folder)
    {
        properties.GetValues(id, keys, out var values);
        try
        {
            if (values.GuidValue(Property(7), out Guid type) < 0) throw new IOException("Brak typu obiektu USB.");
            folder = type == Storage || type == Folder;
            string name = Text(values, 12) ?? Text(values, 4) ?? throw new IOException("Brak nazwy obiektu USB.");
            long size = values.ULong(Property(11), out var bytes) == 0 ? checked((long)bytes) : -1;
            return new(id, Path.Combine(parent, Paths.Segment(name)), size, Timestamp(values), Text(values, 5));
        }
        finally { Free(values); }
    }

    internal StorageInfo? TrySpace()
    {
        try { return Space(); }
        catch (Exception) { return null; }
    }

    internal StorageInfo? Space()
    {
        StorageInfo? ReadSpace(string id)
        {
            properties.GetValues(id, capacityKeys, out var values);
            try
            {
                if (values.ULong(StorageKey(4), out ulong capacity) != 0 ||
                    values.ULong(StorageKey(5), out ulong free) != 0) return null;
                return StorageInfo.FromDevice(capacity, free);
            }
            finally { Free(values); }
        }
        if (storageId != null) return ReadSpace(storageId);
        foreach (var id in Children("DEVICE", default))
        {
            if (ReadSpace(id) is not { } space) continue;
            storageId = id;
            return space;
        }
        return null;
    }

    IEnumerable<string> Children(string id, CancellationToken token)
    {
        content.EnumObjects(0, id, 0, out var objects);
        try
        {
            nint[] buffer = new nint[64];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                uint count;
                try
                {
                    Marshal.ThrowExceptionForHR(objects.Next((uint)buffer.Length, buffer, out count));
                    for (int i = 0; i < count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        yield return Marshal.PtrToStringUni(buffer[i]) ?? throw new IOException("Błędny identyfikator USB.");
                    }
                }
                finally
                {
                    foreach (var pointer in buffer) Marshal.FreeCoTaskMem(pointer);
                    Array.Clear(buffer);
                }
                if (count == 0) yield break;
            }
        }
        finally { Free(objects); }
    }

    public void Scan(Action<Entry> add, Action<string> warning, CancellationToken token)
    {
        var queue = new Queue<(string Id, string Path)>();
        var seen = new HashSet<string> { "DEVICE" };
        queue.Enqueue(("DEVICE", ""));
        while (queue.TryDequeue(out var parent))
        {
            token.ThrowIfCancellationRequested();
            foreach (var id in Children(parent.Id, token))
            {
                if (!seen.Add(id)) continue;
                try
                {
                    var item = Describe(id, parent.Path, out bool folder);
                    if (folder) queue.Enqueue((id, item.Relative));
                    else add(item);
                }
                catch (IOException ex) { warning(ex.Message); }
            }
        }
    }

    // Urządzenie nie istnieje, przerwana operacja, sesja WPD zamknięta, rozłączony obiekt lub telefon.
    public bool IsLost(Exception error) => IsLostCode(error.HResult);
    internal static bool IsLostCode(int code) => unchecked((uint)code) is
        0x80070141 or 0x800701B1 or 0x800703E3 or 0x802A0002 or 0x80010108 or 0x8007048F;

    // Zwykły IOException ukryłby kod rozłączenia i zadanie przeszłoby do następnych plików.
    internal static Exception DeleteError(int code) => IsLostCode(code)
        ? new COMException($"Telefon rozłączył się podczas usuwania (0x{code:X8}).", code)
        : new IOException($"Telefon nie potwierdził usunięcia (0x{code:X8}). Sprawdź bibliotekę.");

    public Stream Read(Entry item, CancellationToken token = default)
    {
        uint optimal = 0;
        resources.GetStream(item.Id, Resource, 0, ref optimal, out var stream);
        return new UsbStream(stream, optimal);
    }

    static void WithObject(string id, Action<IVariants> action)
    {
        var ids = Make<IVariants>("08A99E2F-6D6D-4B80-AF5A-BAF2BCBE4CB9");
        var variant = new Variant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(id) };
        try { ids.Add(variant); action(ids); }
        finally { Marshal.FreeCoTaskMem(variant.Pointer); Free(ids); }
    }

    public void Remove(Entry item, byte[] digest, CancellationToken token, Action beforeDelete)
    {
        void Check()
        {
            var now = Describe(item.Id, item.Folder, out var folder);
            if (folder || string.IsNullOrEmpty(item.Persistent) || now.Persistent != item.Persistent ||
                now.Size != item.Size || now.Modified != item.Modified || now.Name != item.Name)
                throw new IOException("Nie można potwierdzić tożsamości pliku USB. Pozostawiono go na urządzeniu.");
        }
        Check();
        using (var original = Read(item))
            if (!Transfer.Hash(original, token).SequenceEqual(digest)) throw new IOException("Zmiana treści pliku USB.");
        beforeDelete();
        Check();
        WithObject(item.Id, ids =>
        {
            beforeDelete();
            token.ThrowIfCancellationRequested();
            int hr = content.Delete(0, ids, 0);
            if (hr != 0) throw DeleteError(hr);
        });
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        Free(resources); Free(properties); Free(content); Free(keys); Free(capacityKeys);
        try { device.Close(); } catch (COMException) { }
        finally { Free(device); }
    }

    sealed class UsbStream(IStream stream, uint preferred) : Stream
    {
        bool disposed;
        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            ObjectDisposedException.ThrowIf(disposed, this);
            var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                uint bytes = Math.Min((uint)count, preferred < 4096 ? 256 * 1024u : preferred);
                Marshal.ThrowExceptionForHR(stream.Read(pin.AddrOfPinnedObject() + offset, bytes, out uint read));
                if (read > bytes) throw new IOException("Błędny rozmiar danych USB.");
                return (int)read;
            }
            finally { pin.Free(); }
        }
        protected override void Dispose(bool disposing)
        {
            if (!disposed && disposing) { disposed = true; Free(stream); }
            base.Dispose(disposing);
        }
        public override bool CanRead => !disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
