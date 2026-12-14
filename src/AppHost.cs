using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FanClock
{
    internal sealed class AppHost : IDisposable
    {
        internal sealed class LiveReadings
        {
            internal HardwareSnapshot Sample = new HardwareSnapshot();
            internal FrameReadout Fps;
            internal string Error { get; private set; }

            internal void Fail(string message, Action hide, Action<HardwareSnapshot> badge, Action refresh)
            {
                Error = message;
                Sample = new HardwareSnapshot();
                Fps = new FrameReadout();
                hide();
                badge(Sample);
                refresh();
            }
        }

        private readonly SettingsStore store = new SettingsStore();
        private readonly Settings settings;
        private readonly CaptureWorker worker = new CaptureWorker();
        private readonly GameOverlay overlay = new GameOverlay();
        private readonly ForegroundTracker tracker;
        private readonly CompactWindow compact;
        private readonly TrayController tray;
        private readonly MainWindow main;
        private readonly Profiles profiles;
        private readonly MenuItem toggle = new MenuItem { Header = "覆盖游戏", IsCheckable = true };
        private readonly MenuItem targets = new MenuItem { Header = "锁定游戏进程" };
        private DesktopMode desktop = DesktopMode.Main;
        private readonly LiveReadings live = new LiveReadings();
        private GameSession active;
        private bool quitting, suspended;
        private string reason, reported;

        internal static void ConfigureRendering()
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }

        internal static int Run(bool startup, EventWaitHandle wake)
        {
            ConfigureRendering();
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using (var host = new AppHost())
            {
                app.MainWindow = host.main;
                app.SessionEnding += (sender, e) => { if (!host.PrepareExit()) e.Cancel = true; };
                host.Switch(startup ? DesktopMode.Tray : DesktopMode.Main);
                host.worker.Start();
                if (startup && host.settings.StartupEnabled && host.main.ProfilesEnabled)
                    app.Dispatcher.BeginInvoke(new Action(() => host.main.SwitchProfile(host.settings.StartupDefaultIndex)));
                var registration = ThreadPool.RegisterWaitForSingleObject(wake, delegate {
                    if (!app.Dispatcher.HasShutdownStarted) app.Dispatcher.BeginInvoke(new Action(host.Main));
                }, null, Timeout.Infinite, false);
                try { return app.Run(); }
                finally
                {
                    using (var drained = new ManualResetEvent(false))
                        if (registration.Unregister(drained)) drained.WaitOne();
                }
            }
        }

        private AppHost()
        {
            settings = store.Load();
            profiles = new Profiles(settings, new AsusControl());
            tracker = new ForegroundTracker();
            main = new MainWindow(settings, Toggle, TrySave, () => Switch(DesktopMode.Compact), ShowTargets,
                () => Switch(DesktopMode.Tray), worker, overlay, profiles);
            compact = new CompactWindow(settings);
            compact.Moved += delegate { compact.Locate(true); Save(); };
            compact.OpenMain += Main;
            compact.NextProfile += () => main.SwitchProfile((profiles.SelectorIndex + 1) % 4);
            main.ProfileChanged += Update;
            compact.ContextMenu = Menu();
            compact.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
                if (!quitting) { e.Cancel = true; Switch(DesktopMode.Tray); }
            };
            main.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
                if (quitting) return;
                e.Cancel = true;
                if (settings.CloseToTray) Switch(DesktopMode.Tray);
                else main.Dispatcher.BeginInvoke(new Action(Exit));
            };
            main.StateChanged += delegate {
                if (main.WindowState == WindowState.Minimized && !quitting) Switch(DesktopMode.Tray);
            };
            tray = new TrayController(settings, Main, () => Switch(DesktopMode.Compact), Toggle, Save, Exit);
            tray.AddProfiles(profiles, main.SwitchProfile, Save);
            main.ApplyWarning += tray.Warn;
            worker.Sample += s => {
                if (quitting || live.Error != null) return;
                live.Sample = s;
                tray.Update(s);
                Update();
            };
            worker.Frames += (f, message) => {
                if (active == null || live.Error != null) return;
                live.Fps = f;
                reason = message;
                Update();
            };
            worker.Error += message => {
                if (quitting) return;
                reason = null;
                live.Fail(message, overlay.Hide, tray.Update, Update);
                tray.Warn(message);
            };
            tracker.Changed += Focus;
            tracker.Power += sleeping => {
                suspended = sleeping;
                active = null;
                live.Fps = new FrameReadout();
                worker.Change(null, false, sleeping ? EventKind.Sleep : EventKind.Wake);
            };
            SystemEvents.DisplaySettingsChanged += Display;
        }

        private void Focus(long mono)
        {
            if (quitting) return;
            GameSession next = suspended || tracker.Client.IsEmpty ? null : tracker.Target;
            if (next != active)
            {
                active = next;
                reason = null;
                live.Fps = new FrameReadout();
                worker.Change(active, tracker.Manual, EventKind.Background, mono);
            }
            Update();
        }

        private void Display(object sender, EventArgs e)
        {
            if (!main.Dispatcher.HasShutdownStarted) main.Dispatcher.BeginInvoke(new Action(delegate {
                if (!quitting) { compact.Locate(true); tracker.Refresh(); Update(); }
            }));
        }

        private void Main() { Switch(DesktopMode.Main); }
        private void Switch(DesktopMode next)
        {
            if (quitting) return;
            desktop = next;
            if (next != DesktopMode.Main) main.Hide();
            Update();
            if (next == DesktopMode.Main)
            {
                main.WindowState = WindowState.Normal;
                main.Show();
                main.Activate();
            }
        }

        private void Toggle()
        {
            settings.OverlayEnabled = !settings.OverlayEnabled;
            if (!settings.OverlayEnabled) overlay.Dispose();
            Save();
        }
        private void Save() { TrySave(); }
        private bool TrySave()
        {
            bool saved = true;
            try { store.Save(settings); }
            catch (IOException e) { saved = false; tray.Warn(e.Message); }
            catch (UnauthorizedAccessException e) { saved = false; tray.Warn(e.Message); }
            main.SyncSettings();
            tray.Update(live.Sample);
            Update();
            return saved;
        }

        private void Update()
        {
            if (quitting) return;
            bool hasGame = tracker.Target != null;
            var sample = live.Sample;
            var fps = live.Fps;
            string error = live.Error;
            compact.Locate();
            var client = active == null ? System.Drawing.Rectangle.Empty : tracker.Client;
            var view = OverlayCoordinator.Decide(desktop, settings.OverlayEnabled, hasGame, client, compact.Box, error == null);
            if (view.ShowOverlay)
            {
                if (!overlay.Render(tracker.Foreground, client, settings, CompactLayout.Lines(sample,fps,true)))
                {
                    view = OverlayCoordinator.Decide(desktop, settings.OverlayEnabled, hasGame, client, compact.Box, false);
                    if (overlay.LastError != null && reported != overlay.LastError)
                    {
                        reported = overlay.LastError;
                        tray.Warn(reported);
                    }
                }
            }
            else { overlay.Hide(); reported = null; }
            if (view.ShowCompact)
                compact.Data(sample,profiles,CompactLayout.Detail(sample,fps,error ?? tracker.Status ??
                    (active == null ? (hasGame ? "游戏已切出" : "无游戏") : reason ?? (!fps.Fps.HasValue ? "等待帧数据" : null))),main.Applying);
            compact.Present(view.ShowCompact);
            toggle.IsChecked = settings.OverlayEnabled;
            if (desktop != DesktopMode.Main) return;
            string name = !hasGame ? "等待前台游戏" : (tracker.Manual ? "锁定  " : "") + tracker.Target.ProcessName +
                (active == null ? "  ·  已切出" : "");
            main.Update(sample, name, fps, active != null, reason, error ?? tracker.Status);
        }

        private static MenuItem Item(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += delegate { action(); };
            return item;
        }
        private void Populate(ItemCollection items)
        {
            items.Clear();
            var auto = Item("自动选择", () => tracker.Lock(null));
            auto.IsChecked = !tracker.Manual;
            items.Add(auto);
            foreach (var game in tracker.Candidates())
            {
                var item = Item(game.ProcessName.Replace("_", "__") + "   ·   " + game.Pid, () => tracker.Lock(game));
                item.IsChecked = tracker.Manual && TargetSelection.Matches(game, tracker.Target);
                items.Add(item);
            }
        }
        private void ShowTargets(Button button)
        {
            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            Populate(menu.Items);
            menu.IsOpen = true;
        }
        private ContextMenu Menu()
        {
            var menu = new ContextMenu();
            menu.Items.Add(Item("打开主窗口", Main));
            menu.Items.Add(Item("最小化到托盘", () => Switch(DesktopMode.Tray)));
            toggle.Click += delegate { Toggle(); };
            menu.Items.Add(toggle);
            menu.Items.Add(targets);
            menu.Opened += delegate { Populate(targets.Items); };
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("退出", Exit));
            return menu;
        }

        private bool PrepareExit()
        {
            if (quitting) return true;
            if (main.Applying)
            {
                tray.Warn("正在应用档位，请稍后退出。");
                return false;
            }
            quitting = true;
            return true;
        }

        private void Exit()
        {
            if (!quitting && PrepareExit()) Application.Current.Shutdown();
        }

        public void Dispose()
        {
            quitting = true;
            SystemEvents.DisplaySettingsChanged -= Display;
            tracker.Dispose();
            overlay.Dispose();
            tray.Dispose();
            worker.Dispose();
        }
    }
}
