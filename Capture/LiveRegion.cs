using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Dot.Capture;

// One foreground event triggers at most one read. The delay lets the new window settle.
internal sealed class LiveRegion : IDisposable
{
    readonly Foreground callback;
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(450) };
    readonly Action changed;
    nint hook, target;
    public LiveRegion(Action changed)
    {
        this.changed = changed;
        callback = OnForeground;
        settle.Tick += Settled;
        hook = SetWinEventHook(3,3,0,callback,0,0,2); // EVENT_SYSTEM_FOREGROUND, skip own process
        if (hook == 0) throw new InvalidOperationException("Windows could not watch for app changes.");
    }
    void OnForeground(nint h,uint code,nint window,int obj,int child,uint thread,uint time)
    {
        if (hook == 0 || window == 0 || window == target) return;
        target = window;
        settle.Stop();
        settle.Start();
    }
    void Settled(object? sender,EventArgs e)
    {
        settle.Stop();
        if (hook != 0 && GetForegroundWindow() == target) changed();
    }
    public void Dispose()
    {
        settle.Stop();
        if (hook != 0) UnhookWinEvent(hook);
        hook = 0;
        GC.KeepAlive(callback);
    }
    delegate void Foreground(nint h,uint code,nint window,int obj,int child,uint thread,uint time);
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint first,uint last,nint module,Foreground callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint h);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
}
