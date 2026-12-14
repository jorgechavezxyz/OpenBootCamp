using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;

// Drives the Touch Bar while T2 Control runs: draws the current layer on one render thread,
// turns digitizer reports into presses, repeats and slider drags, follows the Fn key and the
// foreground program, and recovers after sleep or a failed transfer.
internal sealed class TouchBarHost : IDisposable
{
    private const int RepeatDelay = 380, RepeatInterval = 70, RetryDelay = 4000, WidgetInterval = 10000;
    // Global: one driver of the Touch Bar on the whole machine, across user sessions (fast user
    // switching) and the service. Signed-in users may wait on it and release it.
    private const string MutexName = @"Global\openbootcamp.TouchBarOwner";

    private readonly object sync = new object();
    private readonly AutoResetEvent wake = new AutoResetEvent(false);
    private readonly Thread renderThread;
    private readonly Semaphore ownership;   // not a mutex: it is taken on a worker thread and released on the UI thread
    private Mutex userOwnership;   // Global\T2Control.TouchBarUser, held by a signed-in T2 Control so the service steps aside
    private volatile bool disposed;

    // Guarded by sync.
    private TouchBarLayout layout;
    private List<TouchBarKey> previewKeys;
    private string program;
    private bool fnHeld, fnLatched;
    private List<TouchBarKey> shown = new List<TouchBarKey>();
    private bool touching, cancelled, fired;
    private int pressed = -1;
    private int sliderAction;
    private float sliderLevel;
    private int expanded = -1;          // slider key currently opened (Control Strip style)
    private readonly Stopwatch openClock = Stopwatch.StartNew();
    private bool panelMoving;            // slider panel opening or closing (set by the render thread)
    // Animation lengths, after macOS: a key lights the instant it is touched and fades out quickly
    // when released; the Control Strip slider opens and closes with a soft ease-in-out.
    // Smooth start and stop (cubic), like Core Animation's default ease-in-ease-out curve.
    private static float EaseInOut(double t) { t = Math.Max(0, Math.Min(1, t)); return (float)(t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2); }

    private const double OpenMs = 250, CloseMs = 200, PressMs = 0, ReleaseMs = 150;

    // 0..1 through an animation of the given length; a length of 0 (PressMs) means instant.
    private static double Progress(System.Diagnostics.Stopwatch clock, double ms)
    {
        return ms <= 0 ? 1 : Math.Min(1, clock.Elapsed.TotalMilliseconds / ms);
    }
    private const int CollapseDelay = 4000;
    private readonly Timer collapseTimer;
    // While a volume or brightness slider is open, follows changes made elsewhere (Windows' own
    // sliders, keys, other apps) so the bar always shows the real level.
    private readonly Timer followTimer;
    private const int FollowInterval = 250;
    private int following;
    private long lastSliderWrite;
    private static readonly Rectangle Bar = new Rectangle(0, 0, TouchBarDisplay.Width, TouchBarDisplay.Height);
    private bool forceFull, reconnect;
    private string status = "Starting the Touch Bar…";

    private TouchBarInput input;
    private TouchBarFnWatcher fnWatcher;
    private TouchBarFnTrace fnTrace;
    private readonly Timer repeatTimer, widgetTimer, retryTimer;
    private readonly SliderWriter sliderWriter = new SliderWriter();

    internal event Action<string> StatusChanged;

    private TouchBarHost(TouchBarLayout layout, Semaphore ownership)
    {
        this.layout = layout;
        this.ownership = ownership;
        repeatTimer = new Timer(delegate { Repeat(); });
        widgetTimer = new Timer(delegate
        {
            if (disposed) return;
            // Touch input can drop on its own (the digitizer re-enumerates) while the display stays up.
            bool inputDead;
            lock (sync) inputDead = (input != null && !input.Running) || (fnTrace != null && fnTrace.Ended);
            if (inputDead) { lock (sync) reconnect = true; TouchBarLog.Write("Touch or Fn input stopped; reconnecting."); }
            if (inputDead || ShowsWidgets()) wake.Set();
        }, null, WidgetInterval, WidgetInterval);
        retryTimer = new Timer(delegate { lock (sync) reconnect = true; wake.Set(); });
        collapseTimer = new Timer(delegate { lock (sync) if (!touching) { expanded = -1; sliderAction = 0; } wake.Set(); });
        followTimer = new Timer(delegate { FollowLevel(); });
        reconnect = true;
        renderThread = new Thread(RenderLoop) { IsBackground = true, Name = "Touch Bar renderer" };
        renderThread.Start();
        SiteIcons.Changed += IconArrived;
        wake.Set();
    }

    // Returns null when another T2 Control process already drives the Touch Bar.
    internal static TouchBarHost Start(TouchBarLayout layout)
    {
        // A process that exits without disposing closes its handle, and the semaphore goes with it.
        Semaphore mutex;
        try
        {
            // Open with only wait and release rights (all a signed-in user is granted); create it if missing.
            try { mutex = Semaphore.OpenExisting(MutexName, System.Security.AccessControl.SemaphoreRights.Modify | System.Security.AccessControl.SemaphoreRights.Synchronize); }
            catch (WaitHandleCannotBeOpenedException)
            {
                var security = new System.Security.AccessControl.SemaphoreSecurity();
                security.SetSecurityDescriptorSddlForm("D:(A;;GA;;;SY)(A;;0x100002;;;AU)");
                bool created;
                mutex = new Semaphore(1, 1, MutexName, out created, security);
            }
        }
        catch (Exception ex) { TouchBarLog.Write("Touch Bar lock unavailable: " + ex.Message); return null; }
        Mutex user = null;
        bool signedIn = Process.GetCurrentProcess().SessionId != 0;
        if (signedIn)
        {
            // Handover: claim the bar, ask the service to let go, and wait until it confirms the
            // port is free, so the two never drive the Touch Bar at the same time.
            try { user = new Mutex(false, TouchBarService.UserMutex); }   // existence is the signal; never owned by a thread
            catch (Exception ex) { TouchBarLog.Write("Could not signal the Touch Bar service: " + ex.Message); }
            TouchBarService.WaitForRelease(7000);
        }
        // The service lets go of the bar (and this lock) during the handover above. Another signed-in
        // user's openbootcamp keeps it: this one then shows nothing until that one quits.
        if (!mutex.WaitOne(signedIn ? 3000 : 0))
        {
            mutex.Dispose();
            if (user != null) user.Dispose();
            return null;
        }
        var result = new TouchBarHost(layout.Clone(), mutex);
        result.userOwnership = user;
        return result;
    }

    internal string Status { get { lock (sync) return status; } }

    internal void SetLayout(TouchBarLayout value)
    {
        lock (sync)
        {
            layout = value.Clone();
            ResetTouch();
            forceFull = true;
        }
        wake.Set();
    }

    // Shows keys from the editor without changing the saved layout; null returns to the layout.
    internal void Preview(List<TouchBarKey> keys)
    {
        lock (sync)
        {
            previewKeys = keys == null ? null : TouchBarKey.Copy(keys);
            ResetTouch();
        }
        wake.Set();
    }

    internal void SetProgram(string name)
    {
        lock (sync)
        {
            if (String.Equals(program, name, StringComparison.OrdinalIgnoreCase))
                return;
            bool before = layout.Apps.ContainsKey(program ?? "");
            program = name;
            bool after = layout.Apps.ContainsKey(program ?? "");
            if (!before && !after)
                return;
            if (!touching) ResetTouch();
        }
        wake.Set();
    }

    // After resume from sleep the device may have been re-enumerated: reopen everything.
    internal void Reconnect()
    {
        lock (sync)
        {
            reconnect = true;
            ResetTouch();
        }
        wake.Set();
    }

    private void IconArrived() { lock (sync) forceFull = true; wake.Set(); }

    private List<TouchBarKey> CurrentKeys()
    {
        if (previewKeys != null) return previewKeys;
        return layout.KeysFor(program, fnHeld || fnLatched);
    }

    private bool ShowsWidgets()
    {
        lock (sync)
            foreach (TouchBarKey key in shown)
                if (TouchBarActions.Kind(key.Action) == TouchBarKind.Widget)
                    return true;
        return false;
    }

    private void ResetTouch()
    {
        if (disposed) return;
        pressed = -1;
        sliderAction = 0;
        expanded = -1;
        cancelled = true;
        repeatTimer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private void SetStatus(string text)
    {
        Action<string> handler;
        lock (sync)
        {
            if (status == text) return;
            status = text;
            handler = StatusChanged;
        }
        if (handler != null)
            try { handler(text); } catch (Exception ex) { Trace.WriteLine(ex); }
    }

    // ───────────── Touch handling (digitizer thread) ─────────────

    private void Touched(bool down, double position)
    {
        TouchBarIdle.Touched();
        Action run = null;
        bool redraw = true;
        lock (sync)
        {
            if (!down)
            {
                if (touching) run = Release();
                touching = false;
            }
            else if (!touching)
            {
                touching = true;
                run = Begin(position);
            }
            else
                redraw = Move(position);   // a resting finger reports ~100 times a second: redraw only on a visible change
        }
        if (redraw) wake.Set();
        if (run != null)
            Run(run);
    }

    private Action Begin(double position)
    {
        List<TouchBarKey> keys = shown;
        cancelled = false;
        fired = false;
        pressed = -1;
        // While the slider grows or shrinks, what is drawn differs from what a tap would hit.
        if (panelMoving) { cancelled = true; return null; }
        collapseTimer.Change(Timeout.Infinite, Timeout.Infinite);
        if (expanded >= 0 && expanded < keys.Count && TouchBarActions.Kind(keys[expanded].Action) == TouchBarKind.Slider)
        {
            RectangleF panel, close, track;
            TouchBarRenderer.SliderPanel(Bar, keys, expanded, true, out panel, out close, out track);
            float x = (float)position * TouchBarDisplay.Width;
            if (x >= panel.Left && x <= panel.Right)
            {
                if (x <= close.Right) { expanded = -1; return null; }   // × closes it
                sliderAction = keys[expanded].Action;
                sliderLevel = TouchBarRenderer.LevelAt(track, x);
                lastSliderWrite = Environment.TickCount;
                sliderWriter.Write(sliderAction, sliderLevel);
                return null;
            }
            expanded = -1;   // touching elsewhere closes it and acts on that key
        }
        int index = TouchBarLayout.KeyAt(keys, position);
        if (index < 0) return null;
        TouchBarKey key = keys[index];
        switch (TouchBarActions.Kind(key.Action))
        {
            case TouchBarKind.Blank:
            case TouchBarKind.Widget:
                return null;
            case TouchBarKind.Slider:
                // A tap opens the compact slider over the neighbouring keys.
                expanded = index;
                openClock.Restart();
                // Reading the level (WMI / Core Audio) is slow: do it off the touch thread and lock.
                int readAction = key.Action;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    float level = SliderWriter.Read(readAction);
                    lock (sync) if (expanded >= 0 && sliderAction == 0) sliderLevel = level;
                    wake.Set();
                });
                collapseTimer.Change(CollapseDelay, Timeout.Infinite);
                followTimer.Change(FollowInterval, FollowInterval);
                return null;
            case TouchBarKind.Repeat:
                pressed = index;
                fired = true;
                repeatTimer.Change(RepeatDelay, RepeatInterval);
                return Fire(key);
            default:
                pressed = index;
                return null;
        }
    }


    private bool Move(double position)
    {
        if (sliderAction != 0 && expanded >= 0 && expanded < shown.Count)
        {
            RectangleF panel, close, track;
            TouchBarRenderer.SliderPanel(Bar, shown, expanded, true, out panel, out close, out track);
            float level = TouchBarRenderer.LevelAt(track, (float)position * TouchBarDisplay.Width);
            if (Math.Abs(level - sliderLevel) >= 0.004f)
            {
                sliderLevel = level;
                lastSliderWrite = Environment.TickCount;
                sliderWriter.Write(sliderAction, level);
                return true;
            }
            return false;
        }
        if (pressed < 0 || cancelled) return false;
        double left, right;
        TouchBarLayout.Span(shown, pressed, out left, out right);
        double slack = 0.01;
        if (position < left - slack || position > right + slack)
        {
            // Sliding off a key cancels it, as on macOS.
            cancelled = true;
            pressed = -1;
            repeatTimer.Change(Timeout.Infinite, Timeout.Infinite);
            return true;
        }
        return false;
    }

    private Action Release()
    {
        Action run = null;
        repeatTimer.Change(Timeout.Infinite, Timeout.Infinite);
        if (sliderAction != 0)
        {
            lastSliderWrite = Environment.TickCount;
            sliderWriter.Write(sliderAction, sliderLevel);
            sliderAction = 0;
        }
        if (expanded >= 0)
            collapseTimer.Change(CollapseDelay, Timeout.Infinite);   // closes itself when left alone
        else if (pressed >= 0 && !cancelled && !fired && pressed < shown.Count)
            run = Fire(shown[pressed]);
        pressed = -1;
        return run;
    }

    private int repeating;

    private void Repeat()
    {
        // The timer doesn't wait for a slow step (brightness goes through WMI): skip ticks while one
        // runs, so steps don't pile up and keep going after the finger lifts.
        if (Interlocked.Exchange(ref repeating, 1) == 1) return;
        try
        {
            Action run = null;
            lock (sync)
                if (touching && pressed >= 0 && !cancelled && pressed < shown.Count)
                    run = Fire(shown[pressed]);
            if (run != null) Run(run);
        }
        finally { Interlocked.Exchange(ref repeating, 0); }
    }

    // Called under sync; returns the work to run outside the lock.
    private Action Fire(TouchBarKey key)
    {
        int action = key.Action;
        string argument = key.Argument;
        if (action == TouchBarActions.FnLayer)
        {
            fnLatched = !fnLatched;
            return null;
        }
        bool fromLatchedLayer = fnLatched && !fnHeld;
        if (fromLatchedLayer && TouchBarActions.Kind(action) != TouchBarKind.Repeat)
            fnLatched = false;   // the latched function layer is one-shot
        return delegate { TouchBarActions.Press(action, argument); };
    }

    private static void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { Trace.WriteLine("Touch Bar action failed: " + ex.Message); }
    }

    private void FnChanged(bool held)
    {
        lock (sync)
        {
            if (fnHeld == held) return;
            fnHeld = held;
            if (!touching) ResetTouch();
        }
        wake.Set();
    }

    // ───────────── Rendering (render thread) ─────────────

    private void RenderLoop()
    {
        TouchBarFrameChannel channel = null;
        var frame = new byte[TouchBarDisplay.FrameBytes];
        using (var bitmap = new Bitmap(TouchBarDisplay.Width, TouchBarDisplay.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
        {
            int lastExpanded = -1, lastPressed = -1, closing = -1, released = -1;
            var closeClock = Stopwatch.StartNew(); var pressClock = Stopwatch.StartNew(); var releaseClock = Stopwatch.StartNew();
            bool wasAnimating = false;
            while (!disposed)
            {
                wake.WaitOne();
                var frameClock = Stopwatch.StartNew();
                bool animating = false;
                if (disposed) break;
                bool reopen, full, partial;
                List<TouchBarKey> keys;
                var state = new TouchBarState();
                lock (sync)
                {
                    reopen = reconnect;
                    reconnect = false;
                    full = forceFull;
                    forceFull = false;
                    partial = layout.PartialUpdates;
                    keys = TouchBarKey.Copy(CurrentKeys());
                    if (!TouchBarKey.Same(shown, keys))
                    {
                        // Different keys (Fn, another program): indexes into the old list are meaningless.
                        pressed = -1; expanded = -1; sliderAction = 0; cancelled = true;
                        closing = -1; released = -1; lastExpanded = -1; lastPressed = -1;
                        repeatTimer.Change(Timeout.Infinite, Timeout.Infinite);
                    }
                    shown = keys;
                    state.Pressed = pressed;
                    state.Expanded = expanded;
                    state.SliderAction = sliderAction;
                    state.SliderLevel = sliderLevel;
                    double t = Math.Min(1, openClock.Elapsed.TotalMilliseconds / OpenMs);
                    state.Open = expanded >= 0 ? EaseInOut(t) : 1;
                    animating = expanded >= 0 && t < 1;
                    // Closing: the panel shrinks back into its key.
                    if (expanded < 0 && lastExpanded >= 0 && lastExpanded < keys.Count) { closing = lastExpanded; closeClock.Restart(); }
                    if (expanded >= 0) closing = -1;
                    lastExpanded = expanded;
                    if (closing >= 0)
                    {
                        double c = Math.Min(1, closeClock.Elapsed.TotalMilliseconds / CloseMs);
                        if (c >= 1) closing = -1;
                        else { state.Expanded = closing; state.Open = 1 - EaseInOut(c); animating = true; }
                    }
                    // Press: quick fade in; release: slower fade out.
                    if (pressed != lastPressed)
                    {
                        if (lastPressed >= 0) { released = lastPressed; releaseClock.Restart(); }
                        if (pressed >= 0) { pressClock.Restart(); if (released == pressed) released = -1; }
                        lastPressed = pressed;
                    }
                    if (pressed >= 0)
                    {
                        double p = Progress(pressClock, PressMs);
                        state.PressAmount = (float)(1 - Math.Pow(1 - p, 2));
                        if (p < 1) animating = true;
                    }
                    if (released >= 0 && released < keys.Count)
                    {
                        double r = Math.Min(1, releaseClock.Elapsed.TotalMilliseconds / ReleaseMs);
                        if (r >= 1) released = -1;
                        else { state.Released = released; state.ReleaseAmount = (float)(1 - EaseInOut(r)); animating = true; }
                    }
                    state.FnLayer = previewKeys == null && (fnHeld || fnLatched);
                    panelMoving = closing >= 0 || (expanded >= 0 && t < 1);
                }
                try
                {
                    if (reopen || channel == null)
                    {
                        Disconnect(ref channel);
                        channel = Connect();
                        if (channel == null) continue;
                        full = true;
                    }
                    using (Graphics g = Graphics.FromImage(bitmap))
                    {
                        g.Clear(Color.Black);
                        TouchBarRenderer.Draw(g, new Rectangle(0, 0, TouchBarDisplay.Width, TouchBarDisplay.Height), keys, state, true);
                    }
                    TouchBarDisplay.Encode(bitmap, frame);
                    var clock = Stopwatch.StartNew();
                    // Animation and slider frames change a few keys: send only the changed columns.
                    // The frame after an animation goes out whole, so nothing stale can remain.
                    bool small = animating || state.SliderAction != 0;
                    channel.Send(frame, partial, full);   // partial updates stay an opt-in setting
                    wasAnimating = small;
                    if (animating)
                    {
                        int rest = 16 - (int)frameClock.ElapsedMilliseconds;   // about 60 frames a second at most
                        if (rest > 0) Thread.Sleep(rest);
                        wake.Set();   // next animation frame
                    }
                    if (clock.ElapsedMilliseconds > 30) TouchBarLog.Write("Slow frame send: " + clock.ElapsedMilliseconds + " ms, " + channel.LastColumns + " columns");
                    SetStatus(input != null ? "Touch Bar active." : "Touch Bar shows the layout. Touch input is unavailable.");
                }
                catch (Exception ex)
                {
                    TouchBarLog.Write("Render failed: " + ex);
                    Disconnect(ref channel);
                    SetStatus("Touch Bar update failed: " + ex.Message + " Retrying…");
                    // Port still held (the service hands it over within a moment): retry soon.
                    var win32 = ex as System.ComponentModel.Win32Exception;
                    int delay = win32 != null && win32.NativeErrorCode == 5 ? 500 : RetryDelay;
                    if (!disposed) retryTimer.Change(delay, Timeout.Infinite);
                }
            }
            // Keys drawn by a program that is no longer running would not respond: blank the bar.
            if (channel != null)
                try { channel.Clear(); } catch (Exception ex) { Trace.WriteLine("Touch Bar clear: " + ex.Message); }
            Disconnect(ref channel);
        }
    }

    private TouchBarFrameChannel Connect()
    {
        string path;
        try { path = TouchBarDisplay.Find(); }
        catch (Exception ex)
        {
            SetStatus(ex.Message);
            retryTimer.Change(RetryDelay * 4, Timeout.Infinite);
            return null;
        }
        if (path == null)
        {
            SetStatus("The Touch Bar display driver is not installed, so the layout is saved but not shown.");
            retryTimer.Change(RetryDelay * 4, Timeout.Infinite);
            return null;
        }
        var channel = new TouchBarFrameChannel(path);
        try
        {
            if (TouchBarDisplay.IsKernelDriver(path))
            {
                var watcher = new TouchBarFnWatcher(path, FnChanged);
                lock (sync) fnWatcher = watcher;
            }
            else
            {
                TouchBarFnTrace trace = TouchBarFnTrace.Open(FnChanged);
                lock (sync) fnTrace = trace;
            }
            TouchBarInput opened = null;
            try { opened = TouchBarInput.Open(Touched); }
            catch (Exception ex) { Trace.WriteLine("Touch Bar input: " + ex.Message); }
            lock (sync) input = opened;
        }
        catch
        {
            channel.Dispose();
            throw;
        }
        return channel;
    }

    private void Disconnect(ref TouchBarFrameChannel channel)
    {
        TouchBarInput oldInput;
        TouchBarFnWatcher oldWatcher;
        TouchBarFnTrace oldTrace;
        lock (sync)
        {
            oldInput = input;
            input = null;
            oldWatcher = fnWatcher;
            fnWatcher = null;
            oldTrace = fnTrace;
            fnTrace = null;
            fnHeld = false;
            touching = false;
            ResetTouch();
        }
        if (oldInput != null) oldInput.Dispose();
        if (oldWatcher != null) oldWatcher.Dispose();
        if (oldTrace != null) oldTrace.Dispose();
        if (channel != null) channel.Dispose();
        channel = null;
    }

    internal bool FnSupported
    {
        get { lock (sync) return (fnWatcher != null && fnWatcher.Supported) || (fnTrace != null && !fnTrace.Ended); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        // Stop touch input first so no callbacks arrive while things are torn down.
        TouchBarInput stopInput;
        lock (sync) { stopInput = input; input = null; }
        if (stopInput != null) try { stopInput.Dispose(); } catch (Exception ex) { Trace.WriteLine(ex.Message); }
        wake.Set();
        // Let the renderer finish first (a frame write can take up to its 5 s timeout).
        // A serial write can take 5 s and its acknowledgement 1.5 s more. Never hand the bar to
        // the service (releasing ownership below) while this renderer may still be writing.
        if (!renderThread.Join(8000))
        {
            TouchBarLog.Write("Touch Bar renderer is slow to stop; waiting.");
            renderThread.Join(15000);
        }
        repeatTimer.Dispose();
        widgetTimer.Dispose();
        retryTimer.Dispose();
        SiteIcons.Changed -= IconArrived;
        collapseTimer.Dispose();
        followTimer.Dispose();
        sliderWriter.Dispose();
        try { ownership.Release(); } catch (SemaphoreFullException) { }
        ownership.Dispose();
        if (userOwnership != null) userOwnership.Dispose();   // closing the last handle lets the service take over
        // wake is not disposed: timer and worker callbacks still running may Set() it, and a Set on a
        // disposed event would end the process. It is one small kernel object.
    }

    private void FollowLevel()
    {
        if (Interlocked.Exchange(ref following, 1) != 0) return;   // a slow read is still running
        try
        {
            int action, index;
            lock (sync)
            {
                if (disposed || expanded < 0 || expanded >= shown.Count)
                {
                    try { followTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch (ObjectDisposedException) { }
                    return;
                }
                // While the finger is on the slider, or just after it set a level that Windows may
                // not report yet, the finger decides.
                if (touching || sliderAction != 0 || Environment.TickCount - lastSliderWrite < 1000) return;
                index = expanded;
                action = shown[index].Action;
            }
            if (TouchBarActions.Kind(action) != TouchBarKind.Slider) return;
            float level = SliderWriter.Read(action);
            lock (sync)
            {
                if (expanded != index || touching || sliderAction != 0 || Environment.TickCount - lastSliderWrite < 1000) return;
                if (Math.Abs(level - sliderLevel) < 0.005f) return;
                sliderLevel = level;
                collapseTimer.Change(CollapseDelay, Timeout.Infinite);   // keep it open while the level moves
            }
            wake.Set();
        }
        catch (ObjectDisposedException) { }
        finally { Interlocked.Exchange(ref following, 0); }
    }

    // Applies slider levels on a worker so slow WMI brightness calls never stall touch handling.
    // Only the latest level is written.
    private sealed class SliderWriter : IDisposable
    {
        private readonly object gate = new object();
        private int action;
        private float level;
        private bool pending, running, closed;

        internal static float Read(int action)
        {
            try
            {
                if (action == TouchBarActions.KeyboardSlider) return KeyboardBacklight.Level;
                return action == TouchBarActions.VolumeSlider ? SystemVolume.Read() : DisplayBrightness.Read() / 100f;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Slider read: " + ex.Message);
                return 0.5f;
            }
        }

        internal void Write(int sliderAction, float value)
        {
            lock (gate)
            {
                if (closed) return;
                action = sliderAction;
                level = value;
                pending = true;
                if (running) return;
                running = true;
            }
            ThreadPool.QueueUserWorkItem(delegate { Drain(); });
        }

        private void Drain()
        {
            while (true)
            {
                int a;
                float v;
                lock (gate)
                {
                    if (!pending || closed) { running = false; return; }
                    pending = false;
                    a = action;
                    v = level;
                }
                try
                {
                    if (a == TouchBarActions.VolumeSlider) SystemVolume.Set(v);
                    else if (a == TouchBarActions.KeyboardSlider) KeyboardBacklight.Set(v);
                    else DisplayBrightness.Set((int)Math.Round(v * 100));
                }
                catch (Exception ex) { Trace.WriteLine("Slider write: " + ex.Message); }
            }
        }

        public void Dispose() { lock (gate) closed = true; }
    }
}
