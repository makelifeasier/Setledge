using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using FormsDataObject = System.Windows.Forms.IDataObject;

namespace Setledge;

// A window handle can be reused after the destination has closed.
internal readonly record struct PasteDestination(nint Handle, uint ThreadId, uint ProcessId)
{
    internal static PasteDestination Capture(nint handle)
    {
        if (handle == 0) return default;
        var thread = GetWindowThreadProcessId(handle, out var process);
        return thread == 0 ? default : new(handle, thread, process);
    }

    internal bool IsCurrent => Handle != 0 && this == Capture(Handle);

    internal PasteDestination ActivatedFrom(PasteDestination previous, bool reset) =>
        previous.Handle != 0 && previous.ProcessId != Environment.ProcessId
            ? previous : reset ? default : this;

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);
}

internal static class OleTransfer
{
    private const string Png = "PNG";
    private const string PngMime = "image/png";
    private const string DibV5 = "Format17";
    private const string Link = "UniformResourceLocatorW";
    private const int MaxUrlBytes = 64 * 1024;
    private const short CfDibV5 = 17;
    private const int MaxImageBytes = 128 * 1024 * 1024;
    private const long MaxImagePixels = 64_000_000;
    private static readonly string[] ImageFormats = [Png, PngMime, DibV5, DataFormats.Dib];
    private static readonly string[] Formats =
        [DataFormats.FileDrop, .. ImageFormats, DataFormats.Bitmap, DataFormats.UnicodeText, DataFormats.Text, Link];
    private static readonly FORMATETC[] NativeFormats = Formats.Select(NativeFormat).ToArray();
    private static readonly FORMATETC FileDescriptors = NativeFormat("FileGroupDescriptorW");
    private static readonly FORMATETC FilePayload = new()
    {
        cfFormat = unchecked((short)DataFormats.GetFormat("FileContents").Id),
        dwAspect = DVASPECT.DVASPECT_CONTENT,
        lindex = 0,
        tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL
    };

    internal static bool CanRead(FormsDataObject? data)
    {
        if (data is null)
            return false;

        return data is ComDataObject native && CanReadNative(native)
            || Formats.Any(format => HasFormat(data, format));
    }

    internal static bool CanReadNative(ComDataObject? data)
    {
        if (data is null)
            return false;

        return NativeFormats.Any(format => SupportsFormat(data, format))
            || SupportsFormat(data, FilePayload) && ReadVirtualImageName(data) is not null;
    }

    internal static ShelfItem? Read(FormsDataObject? data)
    {
        if (data is null)
            return null;

        var paths = Get<string[]>(data, DataFormats.FileDrop)?.Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
        if (paths is { Length: > 0 })
            return new ShelfItem { Paths = paths };

        var nativeData = data as ComDataObject;
        foreach (var format in ImageFormats)
        {
            byte[]? bytes = ReadNativeBytes(nativeData, NativeFormat(format)) ?? ReadManagedBytes(data, format);
            if (bytes is not null && DecodeImage(bytes, format is DibV5 || format == DataFormats.Dib) is { } png)
                return new ShelfItem { Png = png };
        }

        using (var bitmap = ReadNativeBitmap(nativeData))
        {
            var png = EncodePng(bitmap ?? Get<Bitmap>(data, DataFormats.Bitmap));
            if (png is not null)
                return new ShelfItem { Png = png };
        }

        if (ReadVirtualImageName(nativeData) is { } name
            && ReadNativeBytes(nativeData, FilePayload) is { } contents
            && DecodeImage(contents, packedDib: false) is { } imagePng)
            return new ShelfItem { Png = imagePng, Name = name };

        var text = Get<string>(data, DataFormats.UnicodeText) ?? Get<string>(data, DataFormats.Text);
        if (string.IsNullOrEmpty(text))
            text = ReadUrl(data, nativeData);
        return string.IsNullOrEmpty(text) ? null : new ShelfItem { Text = text };
    }

    internal static DataObject? Write(IReadOnlyList<ShelfItem> items)
    {
        if (items.Count == 0)
            return null;

        var data = new DataObject();
        if (items.All(item => item.Paths.Length > 0 && item.Text is null && item.Png is null))
        {
            var paths = new System.Collections.Specialized.StringCollection();
            paths.AddRange(items.SelectMany(item => item.Paths).ToArray());
            data.SetFileDropList(paths);
            return data;
        }

        if (items.All(item => item.Paths.Length == 0 && item.Text is not null && item.Png is null))
        {
            var text = string.Join(Environment.NewLine, items.Select(item => item.Text));
            if (text.Length == 0)
                return null;

            data.SetText(text, TextDataFormat.UnicodeText);
            data.SetData(DataFormats.Text, false, text);
            return data;
        }

        if (items.Count != 1 || items[0] is not { Paths.Length: 0, Text: null, Png: { Length: > 0 } png })
            return null;

        try
        {
            using var input = new MemoryStream(png, writable: false);
            using var image = Image.FromStream(input);
            if ((long)image.Width * image.Height > MaxImagePixels)
                return null;

            using var bitmapFile = new MemoryStream();
            image.Save(bitmapFile, ImageFormat.Bmp);
            byte[] bmp = bitmapFile.ToArray();
            data.SetData(Png, false, new MemoryStream(png, writable: false));
            data.SetData(DataFormats.Dib, false, new MemoryStream(bmp[14..], writable: false));
            // OLE may retain the data object beyond DoDragDrop, so let it own the bitmap.
            data.SetImage(new Bitmap(image));
            return data;
        }
        catch (Exception ex) when (IsTransferFailure(ex))
        {
            return null;
        }
    }

    internal static bool Paste(PasteDestination destination, IReadOnlyList<ShelfItem> items)
    {
        if (!destination.IsCurrent) return false;
        var target = destination.Handle;
        var data = Write(items);
        if (data is null || !destination.IsCurrent)
            return false;

        if (IsIconic(target))
            ShowWindowAsync(target, 9); // SW_RESTORE

        if (GetForegroundWindow() != target && !SetForegroundWindow(target))
            return false;
        if (GetForegroundWindow() != target || !destination.IsCurrent) return false;

        try
        {
            Clipboard.SetDataObject(data, copy: true, retryTimes: 5, retryDelay: 30);
        }
        catch (Exception ex) when (IsTransferFailure(ex))
        {
            return false;
        }

        if (GetForegroundWindow() != target || !destination.IsCurrent)
            return false;

        const ushort ControlKey = 0x11;
        const ushort VKey = 0x56;
        Input[] keys = (GetAsyncKeyState(ControlKey) & 0x8000) != 0
            ? [Key(VKey), Key(VKey, up: true)]
            : [Key(ControlKey), Key(VKey), Key(VKey, up: true), Key(ControlKey, up: true)];
        return SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>()) == keys.Length;
    }

    private static bool HasFormat(FormsDataObject data, string format)
    {
        try
        {
            return data.GetDataPresent(format, autoConvert: false);
        }
        catch (Exception ex) when (IsTransferFailure(ex))
        {
            return false;
        }
    }

    private static T? Get<T>(FormsDataObject data, string format) where T : class
    {
        try
        {
            if (!data.GetDataPresent(format, autoConvert: false))
                return null;

            if (data is ITypedDataObject typed)
                return typed.TryGetData<T>(format, autoConvert: false, out var value) ? value : null;

#pragma warning disable WFDEV005
            return data.GetData(format, autoConvert: false) as T;
#pragma warning restore WFDEV005
        }
        catch (Exception ex) when (IsTransferFailure(ex))
        {
            return null;
        }
    }

    private static byte[]? ReadManagedBytes(FormsDataObject data, string format)
    {
        if (Get<byte[]>(data, format) is { Length: > 0 and <= MaxImageBytes } bytes)
            return bytes;

        try
        {
            if (Get<MemoryStream>(data, format) is { Length: > 0 and <= MaxImageBytes } stream)
                return stream.ToArray();
        }
        catch (Exception ex) when (IsTransferFailure(ex))
        {
            return null;
        }

        return null;
    }

    private static FORMATETC NativeFormat(string format)
    {
        return new FORMATETC
        {
            cfFormat = format switch
            {
                DibV5 => CfDibV5,
                _ => unchecked((short)DataFormats.GetFormat(format).Id)
            },
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = format == DataFormats.Bitmap ? TYMED.TYMED_GDI : TYMED.TYMED_HGLOBAL
        };
    }

    private static bool SupportsFormat(ComDataObject data, FORMATETC format)
    {
        try
        {
            return data.QueryGetData(ref format) == 0;
        }
        catch (Exception ex) when (IsTransferFailure(ex))
        {
            return false;
        }
    }

    private static string? ReadUrl(FormsDataObject data, ComDataObject? nativeData)
    {
        byte[]? bytes = ReadNativeBytes(nativeData, NativeFormat(Link), MaxUrlBytes);
        if (bytes is null)
            return Get<string>(data, Link);

        string url = Encoding.Unicode.GetString(bytes, 0, bytes.Length & ~1);
        int terminator = url.IndexOf('\0');
        return terminator < 0 ? url : url[..terminator];
    }

    private static string? ReadVirtualImageName(ComDataObject? data)
    {
        const int NameOffset = 76; // FILEGROUPDESCRIPTORW.cItems and FILEDESCRIPTORW fields before cFileName.
        const int NameBytes = 260 * sizeof(char);
        byte[]? descriptor = ReadNativeBytes(data, FileDescriptors, 4096);
        if (descriptor is null || descriptor.Length < NameOffset + NameBytes
            || BinaryPrimitives.ReadUInt32LittleEndian(descriptor) != 1)
            return null;

        string name = Encoding.Unicode.GetString(descriptor, NameOffset, NameBytes);
        int end = name.IndexOf('\0');
        if (end >= 0)
            name = name[..end];

        name = Path.GetFileName(name);
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico" or ".tif" or ".tiff" => name,
            _ => null
        };
    }

    private static byte[]? ReadNativeBytes(ComDataObject? data, FORMATETC format, int maxBytes = MaxImageBytes)
    {
        if (data is null || !SupportsFormat(data, format))
            return null;

        try
        {
            data.GetData(ref format, out var medium);
            try
            {
                if (medium.unionmember == 0)
                    return null;

                return medium.tymed switch
                {
                    TYMED.TYMED_HGLOBAL => ReadGlobalBytes(medium.unionmember, maxBytes),
                    TYMED.TYMED_ISTREAM => ReadStreamBytes(medium.unionmember, maxBytes),
                    _ => null
                };
            }
            finally
            {
                ReleaseStgMedium(ref medium);
            }
        }
        catch (Exception ex) when (IsTransferFailure(ex))
        {
            return null;
        }
    }

    private static byte[]? ReadGlobalBytes(nint handle, int maxBytes)
    {
        nuint length = GlobalSize(handle);
        if (length == 0 || length > (nuint)maxBytes)
            return null;

        nint pointer = GlobalLock(handle);
        if (pointer == 0)
            return null;

        try
        {
            var bytes = new byte[(int)length];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    private static byte[]? ReadStreamBytes(nint pointer, int maxBytes)
    {
        object wrapper = Marshal.GetUniqueObjectForIUnknown(pointer);
        try
        {
            if (wrapper is not IStream stream)
                return null;

            using var output = new MemoryStream();
            var chunk = new byte[64 * 1024];
            nint bytesRead = Marshal.AllocCoTaskMem(sizeof(int));
            try
            {
                stream.Seek(0, 0, 0);
                while (true)
                {
                    Marshal.WriteInt32(bytesRead, 0);
                    stream.Read(chunk, chunk.Length, bytesRead);
                    int count = Marshal.ReadInt32(bytesRead);
                    if (count == 0)
                        return output.ToArray();
                    if (count < 0 || count > chunk.Length || output.Length + count > maxBytes)
                        return null;

                    output.Write(chunk, 0, count);
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(bytesRead);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(wrapper);
        }
    }

    private static Bitmap? ReadNativeBitmap(ComDataObject? data)
    {
        var format = NativeFormat(DataFormats.Bitmap);
        if (data is null || !SupportsFormat(data, format))
            return null;

        try
        {
            data.GetData(ref format, out var medium);
            try
            {
                return medium.tymed == TYMED.TYMED_GDI && medium.unionmember != 0
                    ? Image.FromHbitmap(medium.unionmember)
                    : null;
            }
            finally
            {
                ReleaseStgMedium(ref medium);
            }
        }
        catch (Exception ex) when (IsTransferFailure(ex))
        {
            return null;
        }
    }

    private static byte[]? DecodeImage(byte[] bytes, bool packedDib)
    {
        try
        {
            if (packedDib && !TryWrapDib(bytes, out bytes))
                return null;

            using var stream = new MemoryStream(bytes, writable: false);
            using var image = Image.FromStream(stream);
            if (!packedDib && image.RawFormat.Guid == ImageFormat.Png.Guid && (long)image.Width * image.Height <= MaxImagePixels)
                return bytes;

            return EncodePng(image);
        }
        catch (Exception ex) when (IsTransferFailure(ex))
        {
            return null;
        }
    }

    private static bool TryWrapDib(byte[] dib, out byte[] bitmap)
    {
        bitmap = [];
        if (dib.Length < 12)
            return false;

        var header = BinaryPrimitives.ReadUInt32LittleEndian(dib);
        long pixels;
        if (header == 12)
        {
            var bits = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(10));
            pixels = header + (bits is > 0 and <= 8 ? (1 << bits) * 3L : 0);
        }
        else if (header >= 40 && header <= dib.Length)
        {
            var bits = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14));
            var compression = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(16));
            var colors = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(32));
            if (colors == 0 && bits is > 0 and <= 8)
                colors = 1u << bits;

            int masks = header == 40 ? compression switch { 3 => 12, 6 => 16, _ => 0 } : 0;
            pixels = header + colors * 4L + masks;

            if (header >= 124 && BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(56)) is 0x4D424544 or 0x4C494E4B)
            {
                var profileOffset = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(112));
                var profileSize = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(116));
                if (profileOffset == pixels)
                    pixels += profileSize;
            }
        }
        else
        {
            return false;
        }

        if (pixels >= dib.Length)
            return false;

        bitmap = new byte[dib.Length + 14];
        bitmap[0] = (byte)'B';
        bitmap[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(2), bitmap.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(10), (int)pixels + 14);
        dib.CopyTo(bitmap, 14);
        return true;
    }

    private static byte[]? EncodePng(Image? image)
    {
        try
        {
            if (image is null || (long)image.Width * image.Height > MaxImagePixels)
                return null;

            using var output = new MemoryStream();
            image.Save(output, ImageFormat.Png);
            return output.Length <= MaxImageBytes ? output.ToArray() : null;
        }
        catch (Exception ex) when (IsTransferFailure(ex))
        {
            return null;
        }
    }

    private static bool IsTransferFailure(Exception ex) =>
        ex is ArgumentException or ExternalException or InvalidOperationException or IOException or NotSupportedException
            or OutOfMemoryException;

    private static Input Key(ushort code, bool up = false) =>
        new() { Type = 1, Data = new() { Keyboard = new() { Code = code, Flags = up ? 2u : 0u } } };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Code;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint Data;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [DllImport("kernel32.dll")]
    private static extern nuint GlobalSize(nint handle);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalLock(nint handle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint handle);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(nint hWnd, int command);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int size);
}
