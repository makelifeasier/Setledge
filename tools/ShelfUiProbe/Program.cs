using System.Reflection;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Drawing.Imaging;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var source = Assembly.LoadFrom(args[0]);
        var storeType = source.GetType("Setledge.ShelfStore", true)!;
        var windowType = source.GetType("Setledge.ShelfWindow", true)!;
        var paletteType = source.GetType("Setledge.ShelfPalette", true)!;
        var preferencesType = source.GetType("Setledge.ShelfPreferences", true)!;
        var itemType = source.GetType("Setledge.ShelfItem", true)!;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("Setledge-ui-").FullName;
        try { Run(root); }
        finally { Directory.Delete(root, true); }

        void Run(string root)
        {
            using var store = (IDisposable)Activator.CreateInstance(storeType, members, null, [root, null, null], null)!;
            var settings = storeType.GetProperty("Settings", members)!.GetValue(store)!;
            var sample = new Bitmap(128, 128);
            using (var g = Graphics.FromImage(sample))
            {
                g.Clear(Color.LightSkyBlue);
                g.FillEllipse(Brushes.Coral, 25, 25, 78, 78);
            }
            using var image = new MemoryStream();
            sample.Save(image, ImageFormat.Png);
            sample.Dispose();
            void Add(string title, bool pinned, string[]? paths = null, string? text = null, byte[]? png = null, string? tags = null)
            {
                var item = Activator.CreateInstance(itemType)!;
                itemType.GetProperty("Name")!.SetValue(item, title);
                itemType.GetProperty("Paths")!.SetValue(item, paths ?? Array.Empty<string>());
                itemType.GetProperty("Text")!.SetValue(item, text);
                itemType.GetProperty("Png")!.SetValue(item, png);
                itemType.GetProperty("Tags")!.SetValue(item, tags ?? "");
                storeType.GetMethod("Add", members)!.Invoke(store, [item, pinned]);
            }
            Directory.CreateDirectory(Path.Combine(root, "Quarterly workshop"));
            Add("Quarterly workshop", true, [Path.Combine(root, "Quarterly workshop")]);
            Add("Project notes", true, text: "Share the finalized project notes before Friday.", tags: "planning");
            Add("District map.png", false, png: image.ToArray());
            Add("Workshop checklist", false, [@"C:\Example\Checklist.docx", @"C:\Example\Background.pdf"]);
            Add("Send the sample agenda to Jamie", false, text: "Send the sample agenda to Jamie for Wednesday.");
            void Capture(Form form, string file)
            {
                try { form.Show(); }
                catch (Exception e) { Console.WriteLine(e); throw; }
                Application.DoEvents();
                Thread.Sleep(100);
                Application.DoEvents();
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                var path = Path.Combine(Environment.CurrentDirectory, file);
                bitmap.Save(path, ImageFormat.Png);
                Console.WriteLine(path);
            }

            foreach (var theme in args.Contains("--hidden") ? Array.Empty<string>() : new[] { "Light", "Dark" })
            {
                settings.GetType().GetProperty("Theme")!.SetValue(settings, theme);
                using var form = (Form)Activator.CreateInstance(windowType, members, null, [store], null)!;
                form.Location = new Point(36, 42);
                Capture(form, $"shelf-{theme}.png");
                var shelfList = (ListView)form.Controls.Find("TemporaryShelfList", true)[0];
                var row = shelfList.Items[0].Bounds;
                if (shelfList.Top < 25) throw new InvalidOperationException("Shelf header has no dedicated height.");
                if (row.Height < 40 || row.Width < 200) throw new InvalidOperationException($"Unexpected row bounds {row}");
                if (args.Contains("--screenshots")) continue;
                // Select directly. Synthesizing a plain row click would replace the user's clipboard.
                shelfList.Items[0].Selected = true;
                if (shelfList.SelectedItems.Count != 1) throw new InvalidOperationException("Selection did not contain one row.");
                if (theme == "Light")
                {
                    Action changed = () => windowType.GetMethod("RefreshItems", members)!.Invoke(form, []);
                    var @event = storeType.GetEvent("Changed", members)!;
                    @event.GetAddMethod(true)!.Invoke(store, [changed]);
                    var count = shelfList.Items.Count;
                    var action = new Point(row.Right - 25, row.Top + row.Height / 2);
                    SendMessage(shelfList.Handle, 0x0201, IntPtr.Zero, PointParam(action));
                    if (shelfList.Items.Count != count - 1) throw new InvalidOperationException("Row Delete did not remove one item.");
                    ((Button)Descendants(form).Single(control => control.AccessibleName == "Undo delete")).PerformClick();
                    if (shelfList.Items.Count != count) throw new InvalidOperationException("Undo did not restore the row.");
                    var search = (TextBox)Descendants(form).Single(control => control.AccessibleName == "Search shelf");
                    search.Text = "district";
                    if (shelfList.Items.Count != 1) throw new InvalidOperationException("Search did not filter the list.");
                    @event.GetRemoveMethod(true)!.Invoke(store, [changed]);
                }
                form.Hide();
                using var preferences = (Form)Activator.CreateInstance(preferencesType, members, null,
                    [settings, paletteType.GetMethod("From", statics)!.Invoke(null, [theme])], null)!;
                preferences.StartPosition = FormStartPosition.Manual;
                preferences.Location = new Point(36, 42);
                Capture(preferences, $"prefs-{theme}.png");
                preferences.Hide();
            }
            if (args.Contains("--screenshots")) return;
            if (!args.Contains("--hidden"))
                Console.WriteLine("UI list size, section header, selection, row delete, undo and filter verified.");
            using var fontDialog = (Form)Activator.CreateInstance(preferencesType, members, null,
                [settings, paletteType.GetMethod("From", statics)!.Invoke(null, ["Light"])], null)!;
            var fontSize = (NumericUpDown)Descendants(fontDialog).Single(control => control.AccessibleName == "Font size (pt)");
            fontSize.Value = 15;
            var family = (ComboBox)Descendants(fontDialog).Single(control => control.AccessibleName == "Font family");
            family.SelectedItem = "Arial";
            preferencesType.GetMethod("Apply", members)!.Invoke(fontDialog, [settings]);
            var saved = storeType.GetMethod("Save", members)!.Invoke(store, []);
            if (saved is not true) throw new InvalidOperationException("Could not save test preferences.");
            using var reloadedStore = (IDisposable)Activator.CreateInstance(storeType, members, null, [root, null, null], null)!;
            var reloaded = storeType.GetProperty("Settings", members)!.GetValue(reloadedStore)!;
            if (reloaded.GetType().GetProperty("FontSize")!.GetValue(reloaded) is not 15
                || reloaded.GetType().GetProperty("FontFamily")!.GetValue(reloaded) is not "Arial")
                throw new InvalidOperationException("Font settings did not persist.");
            Console.WriteLine("Preferences set Arial 15 pt and a fresh store read back both values.");
            for (var index = 0; index < 1_000; index++)
                Add(index % 2 == 0 ? $"north sample {index}" : $"south sample {index}", false, text: $"Filter benchmark sample {index}");
            using var benchmark = (Form)Activator.CreateInstance(windowType, members, null, [store], null)!;
            benchmark.Location = new Point(40, 40);
            if (!args.Contains("--hidden")) benchmark.Show();
            _ = benchmark.Handle;
            Application.DoEvents();
            var searchField = (TextBox)Descendants(benchmark).Single(control => control.AccessibleName == "Search shelf");
            var list = (ListView)benchmark.Controls.Find("TemporaryShelfList", true)[0];
            _ = list.Handle;
            var samples = new List<double>();
            for (var attempt = -5; attempt < 40; attempt++)
            {
                var timer = Stopwatch.StartNew();
                searchField.Text = attempt % 2 == 0 ? "north sample" : "south sample";
                if (list.Items.Count != 500) throw new InvalidOperationException($"Search benchmark returned {list.Items.Count} results.");
                if (attempt >= 0) samples.Add(timer.Elapsed.TotalMilliseconds);
            }
            samples.Sort();
            Console.WriteLine($"Filter at {benchmark.DeviceDpi * 100 / 96}% DPI, 1,000 rows, 40 samples excluding warmup and deferred painting. P50 {samples[19]:F2} ms, P95 {samples[37]:F2} ms.");
        }

    }

    private static int PointParam(Point p) => p.X | (p.Y << 16);
    private static IEnumerable<Control> Descendants(Control control) =>
        control.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Descendants(child)));

    [DllImport("user32")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wparam, int lparam);
}
