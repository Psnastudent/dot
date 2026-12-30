using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Dot.Skydive;

namespace Dot;

// Opt in with Dot.Tests.exe --control-probe on an interactive desktop.
// Two processes exercise real Windows UIA identities. The fixture's buttons
// only increment counters. Never use desktop capture, mouse or keyboard input.
internal static class ControlBoundaryChecks
{
    private const string Settings = "அமைப்புகள்";
    private const string Send = "அனுப்பு";

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);

    private static void Check(bool value, string description)
    {
        if (!value) throw new InvalidOperationException("UIA probe failed: " + description);
    }

    internal static void RunDisplayChanges()
    {
        var display = new TargetDisplay(1, "fixture-left", new Rectangle(-1920, 0, 1920, 1080), 120, 120);
        var original = new ScreenTarget(Settings, "Button", new Rectangle(-800, 100, 180, 32), "UIA", "42.1")
            { Display = display };
        Check(UiInspector.VerifiedControl(original, original with { Display = display with { } }, "fixture"),
            "same negative-origin monitor");
        foreach (var changed in new TargetDisplay?[]
        {
            null, display with { Monitor = 2 }, display with { Device = "fixture-new" },
            display with { Bounds = new Rectangle(-2560, 0, 2560, 1440) },
            display with { DpiX = 144, DpiY = 144 }, display with { DpiY = 96 }
        })
            Check(!UiInspector.VerifiedControl(original, original with { Display = changed }, "fixture"),
                "stale display metadata at unchanged button coordinates");
        Console.WriteLine("PASS simulated display identity, geometry and DPI changes at fixed button bounds");
    }

    internal static int Run(string mode)
    {
        if (mode == "--control-fixture") return RunFixture();
        RunDisplayChanges();
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, CreateNoWindow = true
        };
        if (System.IO.Path.GetFileName(start.FileName).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ControlBoundaryChecks).Assembly.Location);
        start.ArgumentList.Add("--control-fixture");
        using var fixture = Process.Start(start) ?? throw new InvalidOperationException("Cannot start fixture.");
        string Read() => fixture.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8))
            .GetAwaiter().GetResult() ?? throw new InvalidOperationException("Fixture closed unexpectedly.");
        string Command(string command)
        {
            fixture.StandardInput.WriteLine(command);
            return Read();
        }
        try
        {
            nint hwnd = nint.Parse(Read());
            Check(GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == fixture.Id, "fixture window");
            // A freshly launched child is not always foreground immediately after a capture probe.
            // Only focus the verified test-owned window during setup, never during a tested operation.
            if (GetForegroundWindow() != hwnd) InputDriver.FocusWindow(hwnd);
            Check(SpinWait.SpinUntil(() => GetForegroundWindow() == hwnd, 1500),
                "the fixture needs foreground focus on an unlocked desktop");
            ScreenSnapshot Observe() => new(hwnd, "Dot.Tests", "Control test", false,
                UiInspector.ReadWindowBounds(hwnd), UiInspector.CrawlControls(hwnd), "", [], DateTimeOffset.UtcNow);
            var snapshot = Observe();
            var permission = new SkydiveSettings { AllowDesktopControl = true };
            var action = SkydiveParser.Parse("click " + Settings, false, false);
            Check(action is { Intent: SkydiveIntent.ClickTarget, Target: Settings } &&
                ActionPolicy.EvaluatePlan(action, permission).Allowed, "Tamil navigation parser and policy");
            ActionPolicy.ValidateExecution(action!, permission, hwnd);
            var control = UiInspector.FindActionTarget(snapshot, action!.Target)
                ?? throw new InvalidOperationException("Missing Tamil navigation button in the fixture.");
            var display = control.Display ?? throw new InvalidOperationException("Missing monitor snapshot.");
            Check(display.Monitor != 0 && display.Device.Length > 0 && display.DpiX > 0 && display.DpiY > 0 &&
                display.Bounds.Contains(control.Bounds) && UiInspector.SameDisplay(control), "physical display metadata");
            foreach (var stale in new TargetDisplay?[]
            {
                null, display with { Monitor = 0 }, display with { Device = "fixture-stale" },
                display with { Bounds = Rectangle.Empty }, display with { DpiX = display.DpiX + 24 }
            })
            {
                var staleTarget = control with { Display = stale };
                Check(!UiInspector.SameDisplay(staleTarget) &&
                    !UiInspector.VerifyTargetStillPresent(hwnd, staleTarget, out _) &&
                    !UiInspector.TryInvokeControl(hwnd, staleTarget), "stale display at the live invocation boundary");
            }
            Check(UiInspector.VerifyTargetStillPresent(hwnd, control, out _), "live button hit test");
            Check(UiInspector.TryInvokeControl(hwnd, control), "Tamil navigation invoke");
            Check(SpinWait.SpinUntil(() => Command("counts") == "1 0", 1500), "one navigation callback");
            foreach (var label in new[] { Send, "Enviar", "➤", "Mystery", "Help" })
            {
                var target = snapshot.Controls.Single(t => t.Label == label);
                Check(!UiInspector.VerifyTargetStillPresent(hwnd, target, out _) &&
                      !UiInspector.TryInvokeControl(hwnd, target), "reject " + label);
            }
            Check(snapshot.Controls.Count == 6 && snapshot.Controls.All(t => t.Label.Length > 0),
                "the seventh, unlabelled button is excluded");
            var blocked = SkydiveParser.Parse("click " + Send, false, false);
            Check(blocked is { Intent: SkydiveIntent.ClickTarget } &&
                !ActionPolicy.EvaluatePlan(blocked, permission).Allowed, "Tamil send blocked at planning");
            Check(!UiInspector.TryInvokeControl(hwnd, control with { Source = "OCR" }), "no OCR-only invocation");
            try
            {
                UiInspector.TryInvokeControl(hwnd, control, new CancellationToken(true));
                throw new InvalidOperationException("Stop was ignored.");
            }
            catch (OperationCanceledException) { }
            Command("rename");
            Check(Observe().Controls.Count(t => t.Label == Send) == 2 &&
                !UiInspector.TryInvokeControl(hwnd, control), "name change");
            Command("replace");
            var replacement = Observe().Controls.Single(t => t.Label == Settings);
            Check(replacement.Bounds == control.Bounds && replacement.RuntimeId != control.RuntimeId &&
                !UiInspector.TryInvokeControl(hwnd, control) &&
                UiInspector.VerifyTargetStillPresent(hwnd, replacement, out _), "replacement in identical bounds");
            Command("move");
            var moved = Observe().Controls.Single(t => t.Label == Settings);
            Check(moved.Bounds != replacement.Bounds && !UiInspector.TryInvokeControl(hwnd, replacement) &&
                UiInspector.VerifyTargetStillPresent(hwnd, moved, out _), "moved control");
            Command("resize");
            var resized = Observe().Controls.Single(t => t.Label == Settings);
            Check(resized.Bounds.Size != moved.Bounds.Size && !UiInspector.TryInvokeControl(hwnd, moved) &&
                UiInspector.VerifyTargetStillPresent(hwnd, resized, out _), "resized control");
            uint initialDpi = GetDpiForWindow(hwnd);
            bool anotherDisplay = Command("display") == "changed";
            // Window position and UIA hit-testing can settle on different frames.
            // Poll only the read-only fixture observation. Never retry an invocation.
            ScreenTarget after = resized;
            Check(SpinWait.SpinUntil(() =>
            {
                after = Observe().Controls.Single(t => t.Label == Settings);
                return after.Bounds != resized.Bounds && UiInspector.VerifyTargetStillPresent(hwnd, after, out _);
            }, 1500), $"new location did not settle (foreground={GetForegroundWindow() == hwnd}, moved={after.Bounds != resized.Bounds})");
            Check(!UiInspector.TryInvokeControl(hwnd, resized), "reject the original target after relocation");
            Check(after.Display != null && anotherDisplay == (after.Display.Monitor != display.Monitor),
                "monitor identity follows the relocated fixture");
            Console.WriteLine(anotherDisplay
                ? $"Fixture relocated across monitors ({initialDpi} to {GetDpiForWindow(hwnd)} DPI)"
                : $"Single display ({initialDpi} DPI). Exercised relocation and resize only.");
            Command("fieldOne");
            var firstField = TextInputService.ReadFieldIdentity(hwnd);
            Command("fieldTwo");
            Check(firstField != TextInputService.ReadFieldIdentity(hwnd), "two edits inside one window have distinct identities");
            bool rejected = false;
            try { TextInputService.VerifyFieldIdentity(hwnd, firstField); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "a different field blocks resumed typing");
            Command("fieldOne");
            TextInputService.VerifyFieldIdentity(hwnd, firstField);
            Console.WriteLine("PASS Windows resumed typing identity check rejects the other field in the same window");
            nint other = nint.Parse(Command("blur"));
            Check(SpinWait.SpinUntil(() => GetForegroundWindow() == other, 1500) &&
                !UiInspector.TryInvokeControl(hwnd, after), "focus transferred to second fixture window");
            Check(Command("counts") == "1 0", "no additional callbacks");
            Console.WriteLine("PASS Windows UIA Tamil navigation, blocked localized and unknown actions, icon, " +
                "unnamed, metadata, OCR, Stop, rename, replacement, movement and focus loss");
            return 0;
        }
        finally
        {
            fixture.StandardInput.Close();
            if (!fixture.WaitForExit(3000)) { fixture.Kill(); fixture.WaitForExit(3000); }
        }
    }

    private static int RunFixture()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using var form = new Form
        {
            Text = "Control test", TopMost = true, ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.CenterScreen,
            AutoScaleMode = AutoScaleMode.None, ClientSize = new Size(300, 288)
        };
        using var other = new Form { Text = "Focus test", TopMost = true, ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, Location = new Point(10, 10), Size = new Size(160, 80) };
        int permitted = 0, unexpected = 0;
        Button Add(int index, string label, string id = "")
        {
            var button = new Button { Name = id, Text = label, AccessibleName = label,
                Bounds = new Rectangle(8, 8 + 40 * index, 260, 32) };
            button.Click += (_, _) =>
            {
                if (index == 0 && button.Text == Settings) permitted++;
                else unexpected++;
            };
            form.Controls.Add(button);
            return button;
        }
        var main = Add(0, Settings);
        Add(1, Send);
        Add(2, "Enviar");
        Add(3, "➤");
        Add(4, "Mystery");
        Add(5, "Help", "btnSend");
        Add(6, "");
        using var one = new TextBox { Bounds = new Rectangle(8, 276, 120, 26) };
        using var two = new TextBox { Bounds = new Rectangle(142, 276, 120, 26) };
        form.ClientSize = new Size(300, 314);
        form.Controls.AddRange([one, two]);
        form.Shown += async (_, _) =>
        {
            form.Activate();
            Console.WriteLine(form.Handle);
            while (await Task.Run(Console.ReadLine) is string command)
            {
                switch (command)
                {
                    case "fieldOne": one.Focus(); break;
                    case "fieldTwo": two.Focus(); break;
                    case "rename": main.Text = main.AccessibleName = Send; break;
                    case "replace":
                        main.Dispose();
                        main = Add(0, Settings);
                        break;
                    case "move": main.Left += 12; break;
                    case "resize": main.Width -= 80; break;
                    case "display":
                        var current = Screen.FromControl(form);
                        var next = Screen.AllScreens.FirstOrDefault(s => s.DeviceName != current.DeviceName);
                        var area = (next ?? current).WorkingArea;
                        form.Location = new Point(area.Left + 40, area.Top + 48);
                        Console.WriteLine(next == null ? "same" : "changed");
                        continue;
                    case "blur":
                        other.Show();
                        other.Activate();
                        Console.WriteLine(other.Handle);
                        continue;
                }
                Console.WriteLine($"{permitted} {unexpected}");
            }
            form.Close();
        };
        Application.Run(form);
        return 0;
    }
}
