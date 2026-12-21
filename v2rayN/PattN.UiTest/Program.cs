// PattN-Proton UI test: drives the published PattN.exe through UI Automation, as a user would, in one language.
//   PattN.UiTest <PattN.exe> <screenshot dir> <fa|en> [install]
// Checks:
//   * the main window opens, and Servers -> "Add OpenVPN profile" and "Import OpenVPN .ovpn file(s)" are in its menu;
//   * the OpenVPN editor opens from that menu with every field present, its labels in the language asked for, and the
//     text of labels and buttons actually readable (pixel contrast against their background);
//   * the "chain via" box lists Automatic, Direct and nothing broken; the OpenVPN status line says something;
//   * with "install": the "Install OpenVPN" button installs the bundled MSI and the status line then finds openvpn.exe;
//   * a profile filled in through the editor (remarks, username, password, pasted .ovpn) is saved and shows in the list.
// Screenshots: <lang>-1-main.png, <lang>-2-servers-menu.png, <lang>-3-openvpn-dialog.png, <lang>-4-openvpn-dialog-filled.png,
// <lang>-5-main-after-save.png (and <lang>-3b-after-install.png). Exit code 0 when every check passed.
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text.Json.Nodes;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using ServiceLib.Resx;

internal static class Program
{
    private static readonly List<string> Failures = [];
    private static int _checks;
    private static string _lang = "fa";

    private static void Check(bool ok, string what)
    {
        _checks++;
        Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + $"[{_lang}] " + what);
        if (!ok)
        {
            Failures.Add(what);
        }
    }

    private static string R(string key)
    {
        return ResUI.ResourceManager.GetString(key, new CultureInfo(_lang)) ?? key;
    }

    private const string SampleOvpn = "client\ndev tun\nproto udp\nremote 192.0.2.10 1194\nremote 192.0.2.11 1194\nremote-cert-tls server\nauth-user-pass\n<ca>\n-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----\n</ca>\n";

    private static int Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.WriteLine("usage: PattN.UiTest <PattN.exe> <screenshot dir> <fa|en> [install]");
            return 2;
        }
        var exe = Path.GetFullPath(args[0]);
        var outDir = Directory.CreateDirectory(args[1]).FullName;
        _lang = args[2] == "en" ? "en" : "fa";
        var install = args.Length > 3 && args[3] == "install";
        Console.WriteLine($"== PattN UI test, language {_lang}, exe {exe}");

        foreach (var p in Process.GetProcessesByName("PattN"))
        {
            try { p.Kill(true); p.WaitForExit(5000); } catch { }
        }
        SetLanguage(Path.GetDirectoryName(exe)!, _lang);

        var proc = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! })!;
        using var automation = new UIA3Automation();
        var app = FlaUI.Core.Application.Attach(proc.Id);
        try
        {
            var win = app.GetMainWindow(automation, TimeSpan.FromSeconds(120));
            Check(win != null, "main window opened: " + win?.Title);
            if (win == null)
            {
                return Finish();
            }
            try { win.Patterns.Window.Pattern.SetWindowVisualState(WindowVisualState.Maximized); } catch { }
            win.SetForeground();
            Thread.Sleep(4000);
            Shot(win, Path.Combine(outDir, $"{_lang}-1-main.png"));

            // 1. Servers menu -> the OpenVPN items
            var servers = Retry(() => Find(win, "menuServers"), TimeSpan.FromSeconds(20));
            Check(servers != null, "Servers menu present");
            if (servers == null)
            {
                return Finish();
            }
            Check(servers.Name == R("menuServers"), $"Servers menu named '{R("menuServers")}' (got '{servers.Name}')");
            servers.Click();
            Thread.Sleep(1200);
            var addItem = Retry(() => FindAnywhere(automation, win, "menuAddOpenVpnServer"), TimeSpan.FromSeconds(10));
            var importItem = FindAnywhere(automation, win, "menuImportOpenVpnFiles");
            Check(addItem != null, "menu item 'Add OpenVPN profile' present");
            Check(importItem != null, "menu item 'Import OpenVPN .ovpn file(s)' present");
            Check(addItem?.Name == R("menuAddOpenVpnServer"), $"menu item text is '{R("menuAddOpenVpnServer")}' (got '{addItem?.Name}')");
            Check(importItem?.Name == R("menuImportOpenVpnFiles"), $"import item text is '{R("menuImportOpenVpnFiles")}' (got '{importItem?.Name}')");
            if (addItem != null)
            {
                // The Servers menu is taller than a 1024x768 screen: its last items are reached with the keyboard, as a user
                // would (Up from the top wraps to the last item, Import, then Add OpenVPN profile above it).
                if (InkPixels(addItem).Ink < 15)
                {
                    Keyboard.Press(VirtualKeyShort.UP);
                    Thread.Sleep(300);
                    Keyboard.Press(VirtualKeyShort.UP);
                }
                if (InkPixels(addItem).Ink < 15)
                {
                    Keyboard.Press(VirtualKeyShort.END);
                    Thread.Sleep(300);
                    Keyboard.Press(VirtualKeyShort.UP);
                }
                Thread.Sleep(600);
                Shot(automation.GetDesktop(), Path.Combine(outDir, $"{_lang}-2-servers-menu.png"), win.BoundingRectangle);
                var (ink, _) = InkPixels(addItem);
                Check(ink >= 15, $"menu item text readable ({ink} contrast pixels)");
            }
            if (addItem == null)
            {
                return Finish();
            }
            if (addItem.Patterns.Invoke.IsSupported)
            {
                addItem.Patterns.Invoke.Pattern.Invoke();
            }
            else
            {
                addItem.Click();
            }

            // 2. the OpenVPN editor
            var dlg = Retry(() => win.ModalWindows.FirstOrDefault() ?? FindAnywhere(automation, win, "AddServerOpenVpnWindow")?.AsWindow(), TimeSpan.FromSeconds(20));
            Check(dlg != null, "OpenVPN editor opened");
            if (dlg == null)
            {
                return Finish();
            }
            Thread.Sleep(1500);
            Check(dlg.Title == R("TbOpenVpnTitle"), $"editor title '{R("TbOpenVpnTitle")}' (got '{dlg.Title}')");
            Shot(dlg, Path.Combine(outDir, $"{_lang}-3-openvpn-dialog.png"));

            var labels = new (string Id, string Key)[]
            {
                ("lblTitle", "TbOpenVpnTitle"), ("lblRemarks", "TbRemarks"), ("lblUpstream", "TbOpenVpnUpstream"),
                ("lblUsername", "TbOpenVpnUsername"), ("lblPassword", "TbOpenVpnPassword"), ("lblConfig", "TbOpenVpnConfig"),
                ("lblCredentialsTip", "TbOpenVpnCredentialsTip"), ("lblUpstreamTip", "TbOpenVpnUpstreamTip"),
            };
            foreach (var (id, key) in labels)
            {
                var e = Find(dlg, id);
                Check(e != null, $"label {id} present");
                if (e == null)
                {
                    continue;
                }
                Check(e.Name == R(key), $"label {id} reads '{Short(R(key))}' (got '{Short(e.Name)}')");
                var (ink, bg) = InkPixels(e);
                Check(!e.IsOffscreen && ink >= 15, $"label {id} is on screen and readable ({ink} contrast pixels, background {bg:F0})");
            }
            foreach (var id in new[] { "txtRemarks", "cmbUpstream", "txtUsername", "txtPassword", "txtOvpn" })
            {
                var e = Find(dlg, id);
                Check(e != null && e.IsEnabled && !e.IsOffscreen, $"field {id} present and enabled");
            }
            foreach (var (id, key) in new[] { ("btnBrowse", "TbOpenVpnBrowse"), ("btnSave", "TbConfirm"), ("btnCancel", "TbCancel") })
            {
                var e = Find(dlg, id);
                Check(e != null, $"button {id} present");
                if (e == null)
                {
                    continue;
                }
                Check(e.Name == R(key), $"button {id} reads '{R(key)}' (got '{e.Name}')");
                var (ink, _) = InkPixels(e);
                Check(ink >= 10, $"button {id} text readable ({ink})");
            }

            var status = Find(dlg, "txtOpenVpnStatus");
            Check(status != null && status.Name.Contains("OpenVPN", StringComparison.Ordinal), $"OpenVPN status line: '{status?.Name}'");
            var installBtn = Find(dlg, "btnInstall");
            var missing = status?.Name == R("TbOpenVpnStatusMissing");
            Console.WriteLine($"  info  OpenVPN installed before the test: {!missing}; install button visible: {installBtn is { IsOffscreen: false }}");
            if (missing)
            {
                Check(installBtn != null && !installBtn.IsOffscreen && installBtn.Name == R("TbOpenVpnInstall"), "Install OpenVPN button shown while OpenVPN is missing");
                if (install && installBtn != null)
                {
                    installBtn.Click();
                    var found = Retry(() => Find(dlg, "txtOpenVpnStatus") is { } s && s.Name.StartsWith(R("TbOpenVpnStatusFound").Split('{')[0], StringComparison.Ordinal) ? s : null,
                        TimeSpan.FromMinutes(5));
                    Check(found != null, "one-click install: the status line finds openvpn.exe afterwards: " + found?.Name);
                    Shot(dlg, Path.Combine(outDir, $"{_lang}-3b-after-install.png"));
                }
            }

            // the "chain via" choices
            var combo = Find(dlg, "cmbUpstream")?.AsComboBox();
            if (combo != null)
            {
                combo.Expand();
                Thread.Sleep(700);
                var items = combo.Items.Select(x => x.Name).ToList();
                combo.Collapse();
                Check(items.Contains(R("TbOpenVpnUpstreamAuto")) && items.Contains(R("TbOpenVpnUpstreamDirect")),
                    $"chain-via choices include Automatic and Direct: {string.Join(" | ", items)}");
                Check(combo.SelectedItem?.Name == R("TbOpenVpnUpstreamAuto") || combo.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault == R("TbOpenVpnUpstreamAuto"),
                    $"Automatic is chosen by default (got '{combo.SelectedItem?.Name}')");
                Thread.Sleep(500);
                // What the closed box shows, not just what UI Automation says is selected: its text must be drawn.
                var r = combo.BoundingRectangle;
                var inner = new Rectangle(r.X + 40, r.Y + 8, Math.Max(10, r.Width - 80), Math.Max(4, r.Height - 16));
                var shown = InkPixels(inner);
                Check(shown >= 40, $"the chain-via box shows the chosen item's text ({shown} contrast pixels inside the box)");
            }

            // 3. fill in and save
            var remarks = "ci-proton-" + _lang;
            Find(dlg, "txtRemarks")!.AsTextBox().Text = remarks;
            Find(dlg, "txtUsername")!.AsTextBox().Text = "ci-user";
            var pass = Find(dlg, "txtPassword")!;
            pass.Focus();
            Keyboard.Type("ci-pass");
            Find(dlg, "txtOvpn")!.AsTextBox().Text = SampleOvpn.Replace("\n", "\r\n");
            Thread.Sleep(800);
            Shot(dlg, Path.Combine(outDir, $"{_lang}-4-openvpn-dialog-filled.png"));
            Find(dlg, "btnSave")!.Click();
            var closed = Retry(() => win.ModalWindows.Length == 0 ? win : null, TimeSpan.FromSeconds(15));
            Check(closed != null, "Save closes the editor");
            Thread.Sleep(2500);
            var row = Retry(() => win.FindFirstDescendant(cf => cf.ByName(remarks)), TimeSpan.FromSeconds(10));
            Check(row != null, $"the saved profile '{remarks}' shows in the profile list");
            Shot(win, Path.Combine(outDir, $"{_lang}-5-main-after-save.png"));
        }
        catch (Exception ex)
        {
            Check(false, "unexpected exception: " + ex);
        }
        finally
        {
            try { proc.Kill(true); proc.WaitForExit(10000); } catch { }
        }
        return Finish();
    }

    /// <summary>Sets the language PattN starts in, in its guiNConfig.json (made with just that when there is none yet).</summary>
    private static void SetLanguage(string appDir, string lang)
    {
        var dir = Directory.CreateDirectory(Path.Combine(appDir, "guiConfigs")).FullName;
        var file = Path.Combine(dir, "guiNConfig.json");
        JsonObject root;
        try
        {
            root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file))!.AsObject() : new JsonObject();
        }
        catch
        {
            root = new JsonObject();
        }
        if (root["UiItem"] is not JsonObject ui)
        {
            ui = new JsonObject();
            root["UiItem"] = ui;
        }
        ui["CurrentLanguage"] = lang;
        File.WriteAllText(file, root.ToJsonString());
    }

    private static string Short(string s)
    {
        return s.Length > 50 ? s[..50] + "..." : s;
    }

    private static int Finish()
    {
        Console.WriteLine($"== [{_lang}] {_checks - Failures.Count}/{_checks} checks passed");
        foreach (var f in Failures)
        {
            Console.WriteLine("  FAILED: " + f);
        }
        return Failures.Count == 0 ? 0 : 1;
    }

    private static AutomationElement? Find(AutomationElement root, string id)
    {
        return root.FindFirstDescendant(cf => cf.ByAutomationId(id));
    }

    /// <summary>In the window, or in a popup (a menu's items live in a popup window of the desktop).</summary>
    private static AutomationElement? FindAnywhere(UIA3Automation automation, AutomationElement win, string id)
    {
        return Find(win, id) ?? automation.GetDesktop().FindFirstDescendant(cf => cf.ByAutomationId(id));
    }

    private static T? Retry<T>(Func<T?> f, TimeSpan timeout) where T : class
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            try
            {
                if (f() is { } r)
                {
                    return r;
                }
            }
            catch
            {
                // Not there yet.
            }
            Thread.Sleep(300);
        }
        return null;
    }

    private static void Shot(AutomationElement e, string path, Rectangle? area = null)
    {
        try
        {
            using var img = area is { } r ? Capture.Rectangle(r) : Capture.Element(e);
            img.ToFile(path);
            Console.WriteLine("  shot  " + path);
        }
        catch (Exception ex)
        {
            Console.WriteLine("  shot failed " + path + ": " + ex.Message);
        }
    }

    /// <summary>
    /// The pixels whose luminance differs strongly from the element's dominant (background) colour: the visible strokes of
    /// its text. Text the colour of its background gives about none.
    /// </summary>
    private static int InkPixels(Rectangle area)
    {
        using var img = Capture.Rectangle(area);
        return Ink(img.Bitmap).Ink;
    }

    private static (int Ink, double BgLum) InkPixels(AutomationElement e)
    {
        using var img = Capture.Element(e);
        return Ink(img.Bitmap);
    }

    private static (int Ink, double BgLum) Ink(Bitmap source)
    {
        var bmp = source;
        static double Lum(Color c) => 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
        var hist = new Dictionary<int, int>();
        var lums = new List<double>(bmp.Width * bmp.Height);
        for (var y = 0; y < bmp.Height; y++)
        {
            for (var x = 0; x < bmp.Width; x++)
            {
                var l = Lum(bmp.GetPixel(x, y));
                lums.Add(l);
                var k = (int)(l / 8);
                hist[k] = hist.GetValueOrDefault(k) + 1;
            }
        }
        var bgKey = hist.OrderByDescending(kv => kv.Value).First().Key;
        var bg = lums.Where(l => (int)(l / 8) == bgKey).Average();
        return (lums.Count(l => Math.Abs(l - bg) > 70), bg);
    }
}
