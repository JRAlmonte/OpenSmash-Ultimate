// The launcher driven by a controller (MainWindow.Pad.cs, Visuals/PadNavigation.cs), with simulated pads.
using System.Reflection;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using OpenSmash;
using OpenSmash.Core;
using OpenSmash.Launcher;

static class PadChecks
{
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); Console.WriteLine("PASS " + message); }

    sealed class FakePads : IPadSource
    {
        public string Problem => "";
        public bool Disposed;
        public readonly HashSet<string> Held = new();
        public (short, short) Stick;
        public IReadOnlyList<PadDevice> Pads() => [new PadDevice(1, "Steam Virtual Gamepad", "xbox360", "030079f6de280000ff11000001000000")];
        public ISet<string> Pressed(uint id) => new HashSet<string>(Held);
        public (short X, short Y) LeftStick(uint id) => Stick;
        public void Dispose() => Disposed = true;
    }

    public static void Run(string root, string? shots)
    {
        var project = new Project(root, Project.CurrentPlatform);
        bool built = project.IsBuilt;
        if (!built) { Directory.CreateDirectory(Path.GetDirectoryName(project.GameExecutable)!); File.WriteAllText(project.GameExecutable, "synthetic test fixture"); }
        var window = new MainWindow([], root, enableBackgroundActions: false);
        try
        {
            window.Show(); window.Width = 1280; window.Height = 720;
            var surface = window.Surface; surface.FrozenTime = 5;
            var pads = new FakePads();
            window.PadSourceFactory = () => pads;
            var asked = new List<string>();
            surface.ActionRequested += asked.Add;
            double now = 0;
            void Draw() { Dispatcher.UIThread.RunJobs(); surface.InvalidateVisual(); using var frame = window.CaptureRenderedFrame(); }
            void Tick(double seconds = .02) { now += seconds; window.PadTick(now, true); }
            void Press(string control) { pads.Held.Add(control); Tick(); pads.Held.Clear(); Tick(); Draw(); }
            void Shot(string name) { if (shots == null) return; surface.FrozenTime += 5; Draw(); using var frame = window.CaptureRenderedFrame(); frame!.Save(Path.Combine(shots, name)); }

            Draw();
            pads.Held.Add("south"); Tick(); Tick(); pads.Held.Clear(); Tick(); Draw();
            Check(surface.CurrentView == "home" && surface.PadFocus == "" && asked.Count == 0, "pad: a button held as the launcher comes to the front is not a press");
            Press("dpright");
            Check(surface.PadFocus == "menu:0", "pad: the first press shows the focus, on PLAY");
            Shot("pad-home.png");
            Press("dpright"); Press("dpright");
            Check(surface.PadFocus == "menu:2", "pad: right moves along the home page's buttons");
            Press("south");
            Check(surface.CurrentView == "settings" && surface.PadFocus.StartsWith("set:"), "pad: A opens SETTINGS, with the focus on its first row");
            Shot("pad-settings.png");
            string first = surface.PadFocus;
            Press("dpdown");
            Check(surface.PadFocus.StartsWith("set:") && surface.PadFocus != first, "pad: down goes to the next setting");
            Press("dpup"); Press("dpup");
            Check(surface.PadFocus == "tab:0", "pad: up from the first setting goes to the tabs");
            Press("dpright");
            Check(surface.PadFocus == "tab:1", "pad: right turns the settings' tab");
            Press("dpleft"); Press("dpdown"); Press("south");
            object? Field(string name) => surface.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(surface);
            Check(Field("_openDropdownKey") != null && (int)Field("_dropdownHoverIndex")! >= 0, "pad: A opens a setting's list on its value");
            Press("east");
            Check(Field("_openDropdownKey") == null && surface.CurrentView == "settings", "pad: B closes the list, not the page");

            // every row of every tab, the ones scrolled out of view too
            int tabs = ((Array)Field("_settingsTabs")!).Length;
            var on = surface.GetType().GetMethod("SettingOn", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var visible = surface.GetType().GetMethod("GetVisibleSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var reached = new HashSet<string>();
            for (int t = 0; t < tabs; t++)
            {
                surface.Activate("tab:" + t); Draw(); Draw();
                for (int i = 0; i < 30; i++) { if (surface.PadFocus.StartsWith("set:")) reached.Add(surface.PadFocus.Split(':')[1]); Press("dpdown"); }
            }
            var rows = (Array)visible.Invoke(surface, null)!;
            var all = (Array)Field("_settings")!;
            var missed = rows.Cast<object>().Where(r => (bool)on.Invoke(surface, [r])!).Where(r => !reached.Contains(Array.IndexOf(all, r).ToString()))
                .Select(r => r.GetType().GetField("Key")!.GetValue(r)).ToList();
            Check(missed.Count == 0, "pad: every setting that can be changed is reached " + string.Join(", ", missed));

            pads.Stick = (0, 32000); surface.Activate("tab:0"); Draw(); surface.PadPress(Key.Down); Draw();
            Tick(); Draw(); string held = surface.PadFocus; Tick(.2); Check(surface.PadFocus == held, "pad: a held stick waits before it repeats");
            Tick(.3); Draw(); Check(surface.PadFocus != held, "pad: a held stick repeats");
            pads.Stick = (0, 0); Tick();

            Press("leftshoulder");
            Check(surface.CurrentView == "mods", "pad: the shoulder button changes the page");
            surface.SetMods("{\"mods\":[" + string.Join(",", Enumerable.Range(0, 14).Select(i => $"{{\"name\":\"mod{i:00}\",\"enabled\":true,\"files\":3}}")) + "]}");
            Draw(); Draw();
            var mods = new HashSet<string>();
            for (int i = 0; i < 40; i++) { Press("dpdown"); foreach (string name in surface.SelectedModNames) mods.Add(name); }
            Check(mods.Count == 14, "pad: every mod of a long list is reached, " + mods.Count + " of 14");
            for (int i = 0; i < 4; i++) Press("dpup");
            Shot("pad-mods.png");
            for (int i = 0; i < 6 && !surface.PadFocus.StartsWith("modtoggle:"); i++) Press("dpright");
            asked.Clear(); Press("south");
            Check(asked.Count == 1 && asked[0].StartsWith("modtoggle:"), "pad: A turns the mod in focus on or off");
            asked.Clear(); Press("west");
            Check(asked.SequenceEqual(["act:remove"]), "pad: X asks to remove the mod in focus");

            bool removed = false;
            surface.Confirm("REMOVE MODS?", "Remove it?", () => removed = true); Draw(); Draw();
            Check(surface.PadFocus == "modal:no", "pad: a question starts on CANCEL");
            Shot("pad-question.png");
            Press("dpright"); Check(surface.PadFocus == "modal:yes", "pad: right goes to YES");
            Press("south"); Check(removed && !surface.HasPrompt, "pad: A answers the question");
            surface.Alert("UPDATE DID NOT FINISH", "Update step stopped (exit 1)."); Draw(); Draw();
            Press("south"); Check(!surface.HasPrompt, "pad: A closes a message");
            surface.Alert("UPDATE DID NOT FINISH", "Update step stopped (exit 1)."); Draw();
            surface.Focus(); window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Check(!surface.HasPrompt, "keyboard: Enter closes a message");
            removed = false;
            surface.Confirm("REMOVE MODS?", "Remove it?", () => removed = true); Draw(); Draw();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Check(!surface.HasPrompt && !removed, "keyboard: Enter on a question is its CANCEL until YES is chosen");
            var shader = surface.ShowShaderPrompt(); Draw(); Draw();
            Press("east"); Check(shader.IsCompleted && !surface.HasPrompt, "pad: B leaves the shader question");

            Press("east"); Check(surface.CurrentView == "home", "pad: B goes back to HOME");
            Press("east"); Check(surface.CurrentView == "home" && !asked.Contains("close"), "pad: B on HOME does not close the launcher");
            Press("start"); Check(surface.CurrentView == "play", "pad: Start opens the PLAY page");
            asked.Clear(); Press("south"); Check(asked.Contains("play"), "pad: A on a card starts the game");
            surface.GameRunning = true; Tick();
            Check(pads.Disposed, "pad: the pads are let go while the game runs");
            surface.GameRunning = false;
            surface.Navigate("setup"); now += 20; Draw(); Tick(); Draw();
            Press("dpdown"); Press("dpdown");
            Check(surface.CurrentView == "installer:setup" && surface.PadFocus != "", "pad: the setup page has a focus");
            Shot("pad-setup.png");
            Press("east"); Check(surface.CurrentView == "home", "pad: B leaves the setup of a built game");
        }
        finally
        {
            window.Close();
            if (!built) File.Delete(project.GameExecutable);
        }
    }
}
