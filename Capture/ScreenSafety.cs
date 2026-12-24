using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace Dot.Capture;

// Called on the capture worker, inside ScreenPicker's physical-pixel DPI scope.
// Titles and browser mode labels are transient. Never include them in errors or history.
internal static class ScreenSafety
{
    private const string Blocked = "Screen capture stopped. This area may contain a private, banking or password window. Select a different area.";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex ProtectedApp = new(
        @"^(?:1password.*|onepassword|bitwarden.*|keepass.*|lastpass.*|dashlane.*|keeper(?:passwordmanager)?|enpass.*|nordpass.*|proton[ .-]?pass.*|roboform.*|passwordsafe|pwsafe|safeincloud|authy|(?:microsoft\.)?credentialuibroker|credentialmanager|logonui|consent|windowssecurity|torbrowser|tor|duckduckgo)$", Options);
    private static readonly Regex Sensitive = new(
        @"\b(?:bank|banking|netbank(?:ing)?|onlinebank(?:ing)?|internetbanking|mobilebanking|bankof\w+|\w+bank|hdfc|icici|sbi|yono|kotak|idfc|axisbank|pnb|hsbc|barclays|chase|citibank|wells fargo|paypal|paytm|phonepe|google pay|gpay|bhim|upi|credit card|debit card|account balance|account statement|card details|secure checkout|funds? transfer|otp|one[ -]time (?:code|pin)|passcodes?|passkeys?|passwords?|passwordmanager|1password|bitwarden|keepass\w*|lastpass|dashlane|nordpass|proton pass|roboform|enpass|credential(?:s| manager)?|windows (?:hello|security)|user account control|security key|authenticator|two[ -](?:factor|step) verification)\b|बैंक|வங்கி", Options);
    private static readonly Regex Browser = new(
        @"^(?:chrome|chromium|msedge|brave|firefox|waterfox|librewolf|zen|vivaldi|opera(?:_gx)?|arc|iexplore|floorp|thorium)$", Options);
    private static readonly Regex BrowserTitle = new(
        @"[-—–] (?:google chrome|chromium|microsoft edge|mozilla firefox|brave|opera|vivaldi)$", Options);
    private static readonly Regex PrivateMode = new(
        @"inc[oó]gnit|inkognito|inprivate|private[ -]?(?:browsing|window|tab|mode|session)|off the record|private[rs]? fenster|privater modus|navigation priv[eé]e|navegaci[oó]n privada|ventana privada|navega[cç][aã]o privada|janela an[oô]nima|navigazione in incognito|अनाम|गुप्त|மறைநிலை|தனிப்பட்ட உலாவல்|隐身|無痕|无痕|隐私浏览|シークレット|プライベート|시크릿|инкогнито|приватное окно|التصفح المتخفي|تصفح خاص", Options);

    internal static bool PrivateLabel(string name) => PrivateMode.IsMatch(name) ||
        name.Trim().Equals("Private", StringComparison.OrdinalIgnoreCase);

    internal static bool Allowed(string process, string title, Func<bool> verifyBrowser)
    {
        if (process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) process = process[..^4];
        if (string.IsNullOrWhiteSpace(process) || ProtectedApp.IsMatch(process) || Sensitive.IsMatch(process) ||
            Sensitive.IsMatch(title) || PrivateLabel(title)) return false;
        if (!Browser.IsMatch(process) && !BrowserTitle.IsMatch(title)) return true;
        return !string.IsNullOrWhiteSpace(title) && verifyBrowser();
    }

    // Inspect windows from the top down. Only opaque rectangles can hide the windows underneath.
    internal readonly record struct Layer(Rectangle Bounds, bool Opaque, Func<bool> Check);

    internal static bool Allowed(Rectangle area, IEnumerable<Layer> layers)
    {
        if (area.Width <= 0 || area.Height <= 0) return false;
        var exposed = new List<Rectangle> { area };
        foreach (var layer in layers)
        {
            if (!exposed.Exists(part => part.IntersectsWith(layer.Bounds))) continue;
            if (!layer.Check()) return false;
            if (!layer.Opaque) continue;
            for (int i = exposed.Count - 1; i >= 0; i--)
            {
                var part = exposed[i];
                var cut = Rectangle.Intersect(part, layer.Bounds);
                if (cut.Width <= 0 || cut.Height <= 0) continue;
                exposed.RemoveAt(i);
                if (part.Top < cut.Top) exposed.Add(Rectangle.FromLTRB(part.Left, part.Top, part.Right, cut.Top));
                if (part.Bottom > cut.Bottom) exposed.Add(Rectangle.FromLTRB(part.Left, cut.Bottom, part.Right, part.Bottom));
                if (part.Left < cut.Left) exposed.Add(Rectangle.FromLTRB(part.Left, cut.Top, cut.Left, cut.Bottom));
                if (part.Right > cut.Right) exposed.Add(Rectangle.FromLTRB(cut.Right, cut.Top, part.Right, cut.Bottom));
            }
            if (exposed.Count == 0) break;
            if (exposed.Count > 512) return false;
        }
        return true;
    }

    internal static void EnsureAllowed(Rectangle area)
    {
        try
        {
            if (Allowed(area, Windows(area))) return;
        }
        catch (Exception) { /* A disappearing or inaccessible window is not safe to classify. */ }
        throw new InvalidOperationException(Blocked);
    }

    private static IEnumerable<Layer> Windows(Rectangle area)
    {
        // Snapshot handles before any cross-process accessibility calls.
        var order = new List<nint>();
        if (!EnumWindows((handle, _) => { order.Add(handle); return true; }, 0) || order.Count == 0)
            throw new InvalidOperationException();
        foreach (nint handle in order)
        {
            if (!IsWindowVisible(handle) || IsIconic(handle)) continue;
            if (GetWindowThreadProcessId(handle, out var pid) == 0) throw new InvalidOperationException();
            if (pid == Environment.ProcessId) continue;
            bool exact = DwmGetWindowAttribute(handle, 9 /* extended frame bounds */, out NativeRect rect, 16) == 0;
            if (!exact && !GetWindowRect(handle, out rect)) throw new InvalidOperationException();
            var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (bounds.Width <= 0 || bounds.Height <= 0 || !bounds.IntersectsWith(area)) continue;
            if (DwmGetWindowAttribute(handle, 14 /* cloaked */, out int cloaked, 4) == 0 && cloaked != 0) continue;
            const int transparent = 0x20, layered = 0x80000, noRedirection = 0x200000;
            int style = GetWindowLongW(handle, -20);
            bool opaque = exact && (style != 0 || Marshal.GetLastPInvokeError() == 0) &&
                (style & (transparent | layered | noRedirection)) == 0 && GetWindowRgnBox(handle, out _) == 0 &&
                !(GetWindowDisplayAffinity(handle, out var affinity) && affinity != 0);
            yield return new Layer(bounds, opaque, () => CheckWindow(handle, pid));
        }
    }

    private static bool CheckWindow(nint handle, int pid)
    {
        using var process = Process.GetProcessById(pid);
        var title = new StringBuilder(1024);
        int length = GetWindowTextW(handle, title, title.Capacity);
        if (length >= title.Capacity - 1 || (length == 0 && Marshal.GetLastPInvokeError() != 0)) return false;
        return Allowed(process.ProcessName, title.ToString(), () => RegularBrowser(handle)) &&
            GetWindowThreadProcessId(handle, out int current) != 0 && current == pid;
    }

    // A Chromium Incognito window may have an ordinary title. Only inspect browser chrome.
    // Never inspect document descendants, edit controls, address values, tab names or page content.
    static int checking;
    internal static bool IsRegularBrowser(nint handle) => RegularBrowser(handle);
    private static bool RegularBrowser(nint handle)
    {
        if (Interlocked.CompareExchange(ref checking, 1, 0) != 0) return false;
        // One outstanding MTA worker at most, even when a browser provider hangs indefinitely.
        var check = Task.Run(() =>
        {
            try { return InspectChrome(handle); }
            catch (Exception) { return false; }
            finally { Volatile.Write(ref checking, 0); }
        });
        return check.Wait(900) && check.Result;
    }

    internal static bool IsChromeProfilePickerClass(string className) =>
        className.Equals("ProfilePickerView", StringComparison.Ordinal) ||
        className.Equals("ProfilePickerToolbar", StringComparison.Ordinal);

    private static bool InspectChrome(nint handle)
    {
        var root = AutomationElement.FromHandle(handle);
        var cache = new CacheRequest();
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.ClassNameProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        var queue = new Queue<AutomationElement>();
        queue.Enqueue(root);
        bool modeSeen = false, navigation = false;
        var deadline = Environment.TickCount64 + 850;
        int remaining = 128;
        using (cache.Activate())
        while (queue.TryDequeue(out var entry))
        {
            if (--remaining < 0 || Environment.TickCount64 > deadline) return false;
            foreach (AutomationElement child in entry.FindAll(TreeScope.Children, Condition.TrueCondition))
            {
                var info = child.Cached;
                var type = info.ControlType;
                if (type == ControlType.Document || type == ControlType.Tab || type == ControlType.TabItem ||
                    type == ControlType.Edit || type == ControlType.ComboBox || info.IsOffscreen) continue;
                string kind = info.ClassName + " " + info.AutomationId;
                if (kind.Contains("WebContents", StringComparison.OrdinalIgnoreCase) ||
                    kind.Contains("RenderWidget", StringComparison.OrdinalIgnoreCase)) continue;
                if (PrivateLabel(kind) || kind.Contains("private-browsing", StringComparison.OrdinalIgnoreCase)) return false;
                if (type == ControlType.Pane && IsChromeProfilePickerClass(info.ClassName))
                    modeSeen = true;
                if (type == ControlType.ToolBar && info.AutomationId == "nav-bar") navigation = true;
                // Do not read the names of arbitrary toolbar buttons. A bookmark could contain a URL.
                if (type == ControlType.Button && (kind.Contains("Avatar", StringComparison.OrdinalIgnoreCase) ||
                    kind.Contains("Profile", StringComparison.OrdinalIgnoreCase)))
                {
                    string label = child.Current.Name;
                    if (PrivateLabel(label)) return false;
                    if (!string.IsNullOrWhiteSpace(label)) modeSeen = true;
                }
                if (type == ControlType.Pane || type == ControlType.Group || type == ControlType.ToolBar ||
                    type == ControlType.Custom || type == ControlType.TitleBar || type == ControlType.Window)
                    queue.Enqueue(child);
            }
        }
        // Require a recognizable Chromium mode button or Firefox's native navigation toolbar.
        return modeSeen || navigation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { internal int Left, Top, Right, Bottom; }
    private delegate bool EnumProc(nint hwnd, nint data);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, nint data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] static extern int GetWindowRgnBox(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(nint hwnd, out uint affinity);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int GetWindowTextW(nint hwnd, StringBuilder text, int count);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, int key, out NativeRect rect, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, int key, out int value, int size);
}
