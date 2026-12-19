using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Setledge;

internal static class Program
{
    internal const string Text = "拖放测试 · Drag and drop · 🚀";

    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.OleRequired();
        try
        {
            bool motion = args.Contains("--motion");
            bool placement = args.Contains("--placement");
            bool edge = args.Contains("--edge");
            bool items = args.Contains("--items");
            bool floating = args.Contains("--floating");
            bool collections = args.Contains("--collections");
            int modes = (motion ? 1 : 0) + (placement ? 1 : 0) + (edge ? 1 : 0) + (items ? 1 : 0) + (floating ? 1 : 0) + (collections ? 1 : 0);
            args = args.Where(arg => arg is not ("--motion" or "--placement" or "--edge" or "--items" or "--floating" or "--collections")).ToArray();
            if (args.Length > 2 || modes > 1 || (modes == 1 && args.Length == 0) || ((placement || edge || items || floating || collections) && args.Length > 1))
                throw new ArgumentException("Pass a candidate executable and optionally --placement, --edge, --items, --floating, --collections, or --motion. The standard drag run also accepts Chrome.");

            var png = FixturePng();
            RunLocalChecks(png);

            if (args.Length == 0)
                return 0;

            var exe = Path.GetFullPath(args[0]);
            if (!File.Exists(exe))
                throw new FileNotFoundException("The candidate executable was not found.", exe);

            string? chrome = args.Length == 2 ? Path.GetFullPath(args[1]) : null;
            if (chrome is not null && !File.Exists(chrome))
                throw new FileNotFoundException("The Chrome executable was not found.", chrome);

            using var desktop = new DesktopSmoke(exe, png, chrome, motion, placement, edge, floating, collections, items);
            Application.Run(desktop);
            if (desktop.Failure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(desktop.Failure).Throw();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static byte[] FixturePng()
    {
        using var bitmap = new Bitmap(7, 9);
        bitmap.SetPixel(2, 3, Color.CornflowerBlue);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static void RunLocalChecks(byte[] png)
    {
        string[] paths = [@"C:\Windows", @"C:\Windows\explorer.exe"];
        var files = OleTransfer.Write([new ShelfItem { Paths = paths }]);
        Check(OleTransfer.Read(files)?.Paths.SequenceEqual(paths) == true, "Ordered Windows file list");
        var unicode = OleTransfer.Write([new ShelfItem { Text = Text }, new ShelfItem { Text = "第二行" }]);
        Check(OleTransfer.Read(unicode)?.Text == Text + "\r\n第二行", "Unicode text and multiline selection");
        Check(OleTransfer.Write([new ShelfItem { Paths = paths }, new ShelfItem { Text = Text }]) is null,
            "Mixed native selection remains intact");

        var data = OleTransfer.Write([new ShelfItem { Png = png }]) ?? throw new InvalidOperationException("Image output failed.");
        Check(HasNativeMedium(data, "PNG", TYMED.TYMED_HGLOBAL), "Native PNG HGLOBAL");
        Check(HasNativeMedium(data, DataFormats.Dib, TYMED.TYMED_HGLOBAL), "Native DIB HGLOBAL");
        Check(HasNativeMedium(data, DataFormats.Bitmap, TYMED.TYMED_GDI), "Native GDI bitmap");
        data.SetText("https://example.invalid/fixture.png");
        Check(IsFixtureImage(OleTransfer.Read(data)?.Png), "Raw image takes precedence over URL text");

        using var file = new MemoryStream();
        using (var bitmap = Image.FromStream(new MemoryStream(png)))
            bitmap.Save(file, ImageFormat.Bmp);
        var dib = new DataObject();
        dib.SetData(DataFormats.Dib, false, new MemoryStream(file.ToArray()[14..]));
        Check(IsFixtureImage(OleTransfer.Read(dib)?.Png), "Raw DIB import");

        var browser = new BrowserImageData(png, "fixture.png");
        Check(OleTransfer.CanReadNative(new BrowserImageData(png, "fixture.png", includeText: false)), "Browser virtual-image OLE format query");
        var image = OleTransfer.Read(browser);
        Check(image?.Name == "fixture.png" && IsFixtureImage(image.Png), "Browser indexed IStream image and filename");
        var link = new BrowserImageData(png, "fixture.url");
        Check(OleTransfer.Read(link)?.Text == BrowserImageData.Url, "URL shortcut fallback");
        var registeredUrl = new DataObject();
        registeredUrl.SetData("UniformResourceLocatorW", false, new MemoryStream(Encoding.Unicode.GetBytes(BrowserImageData.Url + "\0")));
        Check(OleTransfer.Read(registeredUrl)?.Text == BrowserImageData.Url, "Registered Windows URL fallback");
        var linkFile = OleTransfer.Write([new ShelfItem { Paths = [@"C:\fixture.url"] }])!;
        linkFile.SetData("UniformResourceLocatorW", false, new MemoryStream(Encoding.Unicode.GetBytes(BrowserImageData.Url + "\0")));
        Check(OleTransfer.Read(linkFile)?.Paths.SequenceEqual([@"C:\fixture.url"]) == true, "Real URL shortcut file keeps its path");
        Check(!OleTransfer.Paste(default, [new ShelfItem { Text = Text }]), "Paste declines a missing target");

        using var control = new Control();
        using var watcher = new DragWatcher(control, _ => { }, () => { }, _ => { }, () => false);
        Console.WriteLine("PASS OLE probe registration and disposal");
    }

    private static bool HasNativeMedium(ComData data, string name, TYMED type)
    {
        var format = new FORMATETC
        {
            cfFormat = ClipboardFormat(name), dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = type
        };
        if (data.QueryGetData(ref format) != 0)
            return false;

        data.GetData(ref format, out var medium);
        try { return medium.tymed == type && medium.unionmember != 0; }
        finally { ReleaseStgMedium(ref medium); }
    }

    internal static bool IsFixtureImage(byte[]? png)
    {
        if (png is null)
            return false;
        using var stream = new MemoryStream(png, writable: false);
        using var bitmap = new Bitmap(stream);
        return bitmap.Size == new Size(7, 9) && bitmap.GetPixel(2, 3).ToArgb() == Color.CornflowerBlue.ToArgb();
    }

    internal static void Check(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {name}");
    }

    private static short ClipboardFormat(string name) => unchecked((short)DataFormats.GetFormat(name).Id);

    private sealed class BrowserImageData(byte[] png, string name, bool includeText = true) : DataObject(DataFormats.UnicodeText, Url), ComData
    {
        internal const string Url = "https://example.invalid/fixture.png";
        private readonly ComData _text = includeText ? new DataObject(DataFormats.UnicodeText, Url) : new DataObject();
        private static readonly short DescriptorFormat = ClipboardFormat("FileGroupDescriptorW");
        private static readonly short FileFormat = ClipboardFormat("FileContents");

        int ComData.QueryGetData(ref FORMATETC request)
        {
            if (request.cfFormat == DescriptorFormat && request.lindex == -1 && request.tymed.HasFlag(TYMED.TYMED_HGLOBAL)
                || request.cfFormat == FileFormat && request.lindex == 0 && request.tymed.HasFlag(TYMED.TYMED_ISTREAM))
                return 0;

            return _text.QueryGetData(ref request);
        }

        void ComData.GetData(ref FORMATETC request, out STGMEDIUM medium)
        {
            if (request.cfFormat == DescriptorFormat)
            {
                var bytes = new byte[596];
                bytes[0] = 1;
                Encoding.Unicode.GetBytes(name).CopyTo(bytes, 76);
                var data = new DataObject();
                data.SetData("FileGroupDescriptorW", false, new MemoryStream(bytes));
                ((ComData)data).GetData(ref request, out medium);
                return;
            }

            if (request.cfFormat == FileFormat)
            {
                Marshal.ThrowExceptionForHR(CreateStreamOnHGlobal(0, true, out var stream));
                try
                {
                    stream.Write(png, png.Length, 0);
                    stream.Seek(0, 0, 0);
                    medium = new STGMEDIUM
                    {
                        tymed = TYMED.TYMED_ISTREAM,
                        unionmember = Marshal.GetComInterfaceForObject(stream, typeof(IStream))
                    };
                }
                finally
                {
                    Marshal.ReleaseComObject(stream);
                }
                return;
            }

            _text.GetData(ref request, out medium);
        }
    }

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    [DllImport("ole32.dll")]
    private static extern int CreateStreamOnHGlobal(nint handle, [MarshalAs(UnmanagedType.Bool)] bool release, out IStream stream);
}
