// A controller drives the launcher (as OpenSmash.Launcher/LauncherForm.Pad.cs does on Windows): the D-pad or left stick
// moves, the bottom face button (A on an Xbox pad) presses, the right one (B) goes back, the shoulder buttons change the
// header's page, Start opens PLAY, the left one (X) removes the mod in focus. Read through the game's own SDL (PadProbe.cs),
// only while a window of the launcher is in front, and never while the game runs: the pads are let go for it.
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using OpenSmash.Launcher;

namespace OpenSmash;

public sealed partial class MainWindow
{
    internal Func<IPadSource>? PadSourceFactory { get; set; }   // (tests: simulated pads; null: the game's SDL)
    readonly System.Diagnostics.Stopwatch _padClock = System.Diagnostics.Stopwatch.StartNew();
    DispatcherTimer? _padTimer;
    IPadSource? _padSource;
    IReadOnlyList<PadDevice> _padList = [];
    readonly HashSet<Key> _padHeld = [];
    Key _padRepeatKey = Key.None;
    double _padTryAt = -100, _padListAt = -100, _padRepeatAt;
    bool _padSkip;   // (the first read after a pause: what is held then was pressed for something else)

    static readonly (string Source, Key Key)[] PadKeys =
    [
        ("dpup", Key.Up), ("dpdown", Key.Down), ("dpleft", Key.Left), ("dpright", Key.Right),
        ("south", Key.Enter), ("east", Key.Escape), ("west", Key.Delete), ("start", Key.Home),
        ("leftshoulder", Key.PageUp), ("rightshoulder", Key.PageDown),
    ];

    void PadStart()
    {
        if (Environment.GetEnvironmentVariable("OPENSMASH_LAUNCHER_PAD") == "0") return;
        _padTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        // (Steam's Game Mode, gamescope, never tells a window that it is active, though it has the keys)
        bool gamescope = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GAMESCOPE_WAYLAND_DISPLAY"));
        _padTimer.Tick += (_, _) => PadTick(_padClock.Elapsed.TotalSeconds, gamescope || IsActive || OwnedWindows.Any(w => w.IsActive));
        _padTimer.Start();
    }

    void PadStop() { _padTimer?.Stop(); _padTimer = null; PadLetGo(); }

    void PadLetGo()
    {
        _padSource?.Dispose();
        _padSource = null;
        _padList = [];
        _padHeld.Clear();
        _padRepeatKey = Key.None;
        _padTryAt = _padListAt = -100;
    }

    internal void PadTick(double now, bool front)
    {
        if (_closed || _project == null && PadSourceFactory == null) return;
        // (off Linux a job may replace the SDL the game brings, so it is let go; Linux uses the system's)
        bool job = !OperatingSystem.IsLinux() && (Surface.OperationRunning || Surface.IsInstalling);
        if (!front || Surface.GameRunning || Surface.StartingGame || Surface.RoomGameRunning || job) { if (_padSource != null || _padTryAt >= 0) PadLetGo(); return; }
        if (Surface.Remap?.Capturing != null) { _padSkip = true; _padRepeatKey = Key.None; return; }   // (that press is the remap page's)
        if (_padSource == null)
        {
            if (now - _padTryAt < 10) return;   // (no SDL: asked again now and then)
            _padTryAt = now;
            IPadSource source;
            try { source = PadSourceFactory?.Invoke() ?? PadSources.ForProject(_project!.Root); }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException) { return; }
            if (source.Problem != "") { source.Dispose(); return; }
            _padSource = source;
            _padSkip = true;
        }
        if (now - _padListAt > 1) { _padList = _padSource.Pads(); _padListAt = now; }   // (plugged in / out)

        var down = new HashSet<Key>();
        foreach (var pad in _padList)
        {
            var held = _padSource.Pressed(pad.Id);
            foreach (var (source, key) in PadKeys) if (held.Contains(source)) down.Add(key);
            var (x, y) = _padSource.LeftStick(pad.Id);
            const int dead = 20000;
            if (Math.Abs((int)x) > Math.Abs((int)y)) { if (x < -dead) down.Add(Key.Left); else if (x > dead) down.Add(Key.Right); }
            else if (y < -dead) down.Add(Key.Up);
            else if (y > dead) down.Add(Key.Down);
        }
        var pressed = _padSkip ? [] : down.Where(k => !_padHeld.Contains(k)).ToList();
        _padSkip = false;
        _padHeld.Clear();
        _padHeld.UnionWith(down);
        if (!down.Contains(_padRepeatKey)) _padRepeatKey = Key.None;
        foreach (var key in pressed)
        {
            if (key is Key.Up or Key.Down or Key.Left or Key.Right) { _padRepeatKey = key; _padRepeatAt = now + .4; }
            PadSend(key);
            if (_closed || _padSource == null) return;
        }
        if (_padRepeatKey != Key.None && now >= _padRepeatAt) { _padRepeatAt = now + .12; PadSend(_padRepeatKey); }
    }

    void PadSend(Key key)
    {
        if (OwnedWindows.LastOrDefault(w => w.IsVisible) is { } dialog) PadDialog(dialog, key);
        else Surface.PadPress(key);
    }

    // (Host / Join, the preset's name: ordinary controls, moved through in their order)
    internal static void PadDialog(Window dialog, Key key)
    {
        var focused = dialog.FocusManager?.GetFocusedElement();
        if (key is Key.Up or Key.Down or Key.Left or Key.Right)
        {
            dialog.FocusManager?.TryMoveFocus(key is Key.Up or Key.Left ? NavigationDirection.Previous : NavigationDirection.Next);
        }
        else if (key == Key.Enter && focused is ToggleButton toggle) toggle.IsChecked = toggle.IsChecked != true;
        else if (key == Key.Enter && focused is Button button) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else if (key is Key.Enter or Key.Escape)
            ((focused as Interactive) ?? dialog).RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = focused ?? dialog });
    }
}
