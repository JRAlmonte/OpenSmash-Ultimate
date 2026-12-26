// The launcher driven without a mouse: a controller (MainWindow.Pad.cs), and the arrow keys and Enter where a page has no
// keys of its own. What can be pressed is what the page drew (_hits, as for the mouse), and the focus is _hover, so every
// button a click reaches is reached and shown the same way. Lists (Settings, MODS) move row by row and scroll.
using System.Drawing;
using Avalonia.Input;

namespace OpenSmash.Visuals;

public sealed partial class ClassicSurface
{
    const string UsernameField = "field:username";   // (a text box over the drawing: no hit of its own)
    static readonly string[] HeaderPages = ["nav:home", "nav:play", "nav:mods", "nav:settings", "nav:competitive"];
    bool _pad;   // (the focus is the pad's, until the mouse moves)
    internal string PadFocus => _hover;

    static bool IsOption(string id) => id.Contains(":opt:");

    List<(string Id, RectangleF R)> PadTargets()
    {
        // (a prompt draws a hit over the whole window first, then its buttons)
        int from = _hits.FindLastIndex(h => h.Id.EndsWith(":block")) + 1;
        var hits = _hits.Skip(from).ToList();
        if (_modal == null && hits.Any(h => IsOption(h.Id))) return hits.Where(h => IsOption(h.Id)).ToList();
        var ids = hits.Select(h => h.Id).ToHashSet();
        var targets = hits.Where(h => h.Id is not ("" or "min" or "brand" or "log" or "modscroll" or "setscroll")
            && (h.Id != "close" || IsInstaller) && !h.Id.StartsWith("step:") && !h.Id.StartsWith("vol:")
            && !ids.Contains(h.Id + ":dd")   // (a settings row and its control do the same)
            && !(h.Id.StartsWith("modrow:") && ids.Contains("modopen:" + (ModRow(h.Id))))).ToList();
        if (_username.IsVisible)
            targets.Add((UsernameField, new((float)(_usernameRect.X * _pixelScale), (float)(_usernameRect.Y * _pixelScale),
                (float)(_usernameRect.Width * _pixelScale), (float)(_usernameRect.Height * _pixelScale))));
        return targets;
    }

    /// <summary>The line of the MODS list an id belongs to, or -1.</summary>
    int ModRow(string id)
    {
        int colon = id.LastIndexOf(':');
        if (colon < 0 || !int.TryParse(id[(colon + 1)..], out int n)) return -1;
        if (id.StartsWith("modrow:")) return n - ModActionCount;
        return id.StartsWith("modopen:") || id.StartsWith("modtoggle:") || id.StartsWith("modpick:dd:") ? n : -1;
    }

    /// <summary>The visible setting an id belongs to, or -1.</summary>
    int SettingRow(string id)
    {
        if (!id.StartsWith("set:") || !int.TryParse(id.Split(':')[1], out int n) || n < 0 || n >= _settings.Length) return -1;
        return Array.IndexOf(GetVisibleSettings(), _settings[n]);
    }

    string DefaultTarget(List<(string Id, RectangleF R)> targets)
    {
        if (targets.Count == 0) return "";
        // (a question starts on its "no": pressing A twice does not remove a mod)
        string[] wanted = HasPrompt ? ["modal:no", "modal:yes", "update_prompt:update", "newmods:build"]
            : _view switch
            {
                "home" => ["menu:0", "menu:1"],
                "play" => ["play:" + _launchMode],
                "setup" => ["act:install", "act:resume", "act:continue"],
                _ => [],
            };
        foreach (string id in wanted) if (targets.Any(t => t.Id == id)) return id;
        if (HasPrompt) return targets[^1].Id;
        if (_view == "settings" && targets.FirstOrDefault(t => t.Id.StartsWith("set:")).Id is { } row) return row;
        if (_view == "settings") return "tab:" + _settingsTab;
        var page = targets.Where(t => !HeaderPages.Contains(t.Id) && t.Id is not ("close" or "nav:back")).ToList();
        return (page.Count > 0 ? page : targets).OrderBy(t => t.R.Top).ThenBy(t => t.R.Left).First().Id;
    }

    void FocusTarget(string id)
    {
        _hover = id;
        if (id == UsernameField) { _username.Focus(); return; }
        if (_username.IsFocused || _settingEdit.IsFocused) Focus();
        int mod = _view == "mods" ? ModRow(id) : -1, setting = _view == "settings" ? SettingRow(id) : -1;
        if (mod >= 0 && mod < _modLines.Count)
        {
            _sel = ModActionCount + mod;   // (REMOVE and its key take the row in focus)
            int top = _modLines.Take(mod).Sum(m => m.RowH), bottom = top + _modLines[mod].RowH, view = (int)ModListView;
            if (top < _modScroll) _modScroll = top; else if (bottom > _modScroll + view) _modScroll = Math.Max(0, bottom - view);
        }
        if (setting >= 0)
        {
            _sel = setting;
            if (setting < _rowTop.Length)
            {
                float top = _rowTop[setting], bottom = top + _settingsRowH;
                if (top < _settingsScroll) _settingsScroll = top;
                else if (bottom > _settingsScroll + _settingsViewH) _settingsScroll = Math.Clamp(bottom - _settingsViewH, 0, _settingsMaxScroll);
            }
        }
    }

    /// <summary>The next row of the list the focus is in, also one that is scrolled out of view; null at its end.</summary>
    string? NextRow(string id, int step)
    {
        if (_view == "mods" && ModRow(id) is >= 0 and var mod)
        {
            int next = mod + step;
            if (next < 0 || next >= _modLines.Count) return null;
            var line = _modLines[next];
            if (id.StartsWith("modtoggle:")) return "modtoggle:" + next;
            if (id.StartsWith("modpick:")) return (line.Pick && line.Variants.Length > 0 ? "modpick:dd:" : "modtoggle:") + next;
            return line.Header ? "modopen:" + next : "modrow:" + (ModActionCount + next);
        }
        if (_view == "settings" && SettingRow(id) is >= 0 and var row)
        {
            var visible = GetVisibleSettings();
            int start = SectionStart(_settingsTab), end = start + _settingsTabs[_settingsTab].SettingKeys.Count(SettingVisible);
            for (int next = row + step; next >= start && next < end; next += step)
                if (SettingOn(visible[next]))
                    return "set:" + Array.IndexOf(_settings, visible[next]) + (visible[next].Slider ? "" : ":dd");
        }
        return null;
    }

    static string? Nearest(List<(string Id, RectangleF R)> targets, RectangleF from, Key key)
    {
        string? best = null;
        float least = float.MaxValue;
        bool vertical = key is Key.Up or Key.Down;
        foreach (var (id, r) in targets)
        {
            float ahead = key switch
            {
                Key.Up => from.Top - r.Bottom, Key.Down => r.Top - from.Bottom,
                Key.Left => from.Left - r.Right, _ => r.Left - from.Right,
            };
            if (ahead < -2) continue;   // (beside or behind)
            float aside = vertical ? Math.Max(0, Math.Max(r.Left - from.Right, from.Left - r.Right))
                                   : Math.Max(0, Math.Max(r.Top - from.Bottom, from.Top - r.Bottom));
            float centre = vertical ? Math.Abs(r.Left + r.Width / 2 - from.Left - from.Width / 2)
                                    : Math.Abs(r.Top + r.Height / 2 - from.Top - from.Height / 2);
            float cost = Math.Max(0, ahead) + 3 * aside + .05f * centre;
            if (cost < least) { least = cost; best = id; }
        }
        return best;
    }

    /// <summary>One press: the arrows, Enter (A), Escape (B), PageUp / PageDown (the shoulders), Delete (X), Home (Start).</summary>
    internal void PadPress(Key key)
    {
        _pad = true;
        _keys = false;   // (one focus is shown, not the keyboard's beside it)
        PadPressCore(key);
        UpdateNativeControls();
        InvalidateVisual();
    }

    void PadPressCore(Key key)
    {
        if (_settingEdit.IsFocused || _editingKey != null)
        {   // (a value being typed: any button keeps it, a direction moves on)
            CommitEdit(); Focus();
            if (key is Key.Enter or Key.Escape) return;
        }
        if (_openDropdownKey != null && !HasPrompt)
        {
            if (key is Key.Up or Key.Down or Key.Enter or Key.Escape)
            {
                if (_view == "mods") HandleModsKey(key); else HandleSettingsKey(key);
                return;
            }
            _openDropdownKey = null;
        }
        if (key == Key.Escape) { PadBack(); return; }

        var targets = PadTargets();
        if (targets.Count == 0) return;
        if (!HasPrompt && !IsInstaller)
        {
            if (key is Key.PageUp or Key.PageDown)
            {
                var pages = HeaderPages.Where(p => targets.Any(t => t.Id == p)).ToList();
                if (pages.Count == 0) return;
                string here = _view switch { "home" => "nav:home", "play" => "nav:play", "settings" or "remap" or "rooms" => "nav:settings", "competitive" => "nav:competitive", _ => "nav:mods" };
                int at = pages.IndexOf(here), step = key == Key.PageUp ? pages.Count - 1 : 1;
                Activate(pages[at < 0 ? 0 : (at + step) % pages.Count]);
                return;
            }
            if (key == Key.Home) { if (_view != "play") Activate("nav:play"); return; }
            if (key == Key.Delete)
            {
                if (_view == "mods" && _sel >= ModActionCount && targets.Any(t => t.Id == "act:remove")) Activate("act:remove");
                return;
            }
        }
        if (key is Key.PageUp or Key.PageDown or Key.Home or Key.Delete) return;

        var current = targets.FirstOrDefault(t => t.Id == _hover);
        if (current.Id == null) { FocusTarget(DefaultTarget(targets)); return; }   // (the first press shows where the focus is)
        if (key == Key.Enter) { PadActivate(current.Id); return; }

        int setting = _view == "settings" && !HasPrompt ? SettingRow(current.Id) : -1;
        if (key is Key.Left or Key.Right)
        {
            int step = key == Key.Left ? -1 : 1;
            if (setting >= 0 && GetVisibleSettings()[setting] is { Slider: true } slider)
            {
                int.TryParse(GetSetting(slider.Key), out int value);
                ChangeSetting(slider.Key, Math.Clamp(value + 5 * step, 0, 100).ToString());
                return;
            }
            if (setting >= 0 || current.Id.StartsWith("tab:")) { TurnTab(step); return; }
        }
        else if (!HasPrompt && NextRow(current.Id, key == Key.Up ? -1 : 1) is { } row) { FocusTarget(row); return; }
        // (up from the settings goes to the tab that is open, not to the one that happens to be above)
        if (setting >= 0 && key == Key.Up) { FocusTarget("tab:" + _settingsTab); return; }

        var others = targets.Where(t => t.Id != current.Id).ToList();
        if (Nearest(others, current.R, key) is { } next) FocusTarget(next);
        else if (_view == "settings" && !HasPrompt && key is Key.Left or Key.Right) TurnTab(key == Key.Left ? -1 : 1);
    }

    void TurnTab(int step)
    {
        int tab = (_settingsTab + step + _settingsTabs.Length) % _settingsTabs.Length;
        Activate("tab:" + tab);
        FocusTarget("tab:" + tab);
    }

    void PadActivate(string id)
    {
        if (id == UsernameField) { Focus(); return; }   // (typed: the focus stays on it, the keys go back to the page)
        Activate(id);
        if (_openDropdownKey == null) return;
        // (a list opens on the value it has)
        if (_settings.FirstOrDefault(s => s.Key == _openDropdownKey) is { } setting)
            _dropdownHoverIndex = Math.Max(0, Array.IndexOf(setting.Values, GetSetting(setting.Key)));
        else if (_modLines.FirstOrDefault(m => "modpick:" + m.GroupKey == _openDropdownKey) is { } line)
            _dropdownHoverIndex = Math.Clamp(line.Active, 0, Math.Max(0, line.Variants.Length - 1));
    }

    void PadBack()
    {
        if (_username.IsFocused) { Focus(); return; }
        if (!HasPrompt)
        {
            if (!IsInstaller && _view == "home") return;   // (B on HOME does not close the launcher)
            string? back = _view == "remap" ? null : new[] { "nav:back", "act:back", "act:home" }.FirstOrDefault(id => _hits.Any(h => h.Id == id));
            if (back != null && (IsInstaller || back == "nav:back")) { Activate(back); return; }
            if (IsInstaller && !IsFirstRun) return;
        }
        OnKeyDown(new KeyEventArgs { Key = Key.Escape, RoutedEvent = KeyDownEvent });
    }

    // (a button's own highlight is made for a pointer beside it: a frame says where the pad is, from a sofa too)
    void PaintPadFocus(Graphics g)
    {
        if (!_pad || _editingKey != null || _openDropdownKey != null || _hover == "") return;
        var focus = PadTargets().FirstOrDefault(t => t.Id == _hover);
        if (focus.Id == null) return;
        float m = 4 * _s;
        using var pen = new Pen(ArtworkTheme.Accent, Math.Max(2, 2.5f * _s));
        g.DrawRectangle(pen, focus.R.X - m, focus.R.Y - m, focus.R.Width + 2 * m, focus.R.Height + 2 * m);
    }

    // (after each drawing: a page or a prompt that opened, or a button that went away, leaves the focus on something that is there)
    void KeepPadFocus()
    {
        if (!_pad || _pressed != "" || _editingKey != null || _openDropdownKey != null) return;
        var targets = PadTargets();
        if (targets.Count == 0 || targets.Any(t => t.Id == _hover)) return;
        if (_view == "settings" && !HasPrompt && SettingRow(_hover) >= SectionStart(_settingsTab) && _hover.StartsWith("set:")
            && SettingRow(_hover) < SectionStart(_settingsTab) + _settingsTabs[_settingsTab].SettingKeys.Count(SettingVisible)
            && SettingOn(GetVisibleSettings()[SettingRow(_hover)])) return;   // (scrolled to, drawn with the next frame)
        if (_view == "mods" && !HasPrompt && ModRow(_hover) is >= 0 and var mod && mod < _modLines.Count) return;
        _hover = DefaultTarget(targets);
        if (_hover == UsernameField) _hover = "";
        Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual);
    }

    /// <summary>The arrow keys and Enter on a page or a prompt without keys of its own; false: the page's own handling.</summary>
    bool HandleFocusKey(Key key)
    {
        if (key is not (Key.Up or Key.Down or Key.Left or Key.Right or Key.Enter)) return false;
        bool choices = _pluginPrompt || _newModsPrompt || _rebuildPrompt || _shaderPrompt || _updatePrompt || _sharePrompt || _checkModsPrompt;
        if (_modal == null && choices && key == Key.Enter && !(_pad && PadTargets().Any(t => t.Id == _hover))) return false;   // (their Enter)
        if (!HasPrompt && !IsInstaller && _view is "home" or "play" or "settings" or "mods" && !HasPrompt) return false;
        // (a message with one button: Enter alone closes it)
        if (_modal is { Mid: "", No: "" } && key == Key.Enter) { Activate("modal:yes"); return true; }
        PadPress(key);
        return true;
    }
}
