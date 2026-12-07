using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LyricsOverlay.Services;

namespace LyricsOverlay
{
    public partial class App : Application
    {
        private const string MutexName = @"Local\SpotifyLyricsOverlay.SingleInstance";
        private const string SignalName = @"Local\SpotifyLyricsOverlay.ShowSettings";

        private Mutex? _mutex;
        private EventWaitHandle? _signal;
        private AppController? _controller;
        private int _crashCount;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterApplicationRestart(string? pwzCommandline, int dwFlags);

        protected override void OnStartup(StartupEventArgs e)
        {
            // Nur eine Instanz: zweiter Start öffnet die Einstellungen der laufenden Instanz.
            _mutex = new Mutex(true, MutexName, out bool isFirst);
            if (!isFirst)
            {
                try
                {
                    using var ev = EventWaitHandle.OpenExisting(SignalName);
                    ev.Set();
                }
                catch { }
                Shutdown();
                return;
            }

            base.OnStartup(e);
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Error("Unbehandelter Fehler (AppDomain).", ex.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Error("Unbeobachteter Task-Fehler.", ex.Exception); ex.SetObserved(); };

            // Nach einem Absturz startet Windows die App automatisch neu (sofern sie > 60 s lief).
            try { RegisterApplicationRestart(AutostartService.AutostartArg, 0); } catch { }

            Log.Info("Start " + typeof(App).Assembly.GetName().Version + " Argumente: " + string.Join(' ', e.Args));

            _signal = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName);
            var t = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        _signal.WaitOne();
                        Dispatcher.BeginInvoke(new Action(() => _controller?.ShowFirstInstanceSignal()));
                    }
                    catch { return; }
                }
            }) { IsBackground = true, Name = "SingleInstanceSignal" };
            t.Start();

            bool autostart = e.Args.Any(a => string.Equals(a, AutostartService.AutostartArg, StringComparison.OrdinalIgnoreCase));
            try
            {
                _controller = new AppController();
                _controller.Start(autostart);
            }
            catch (Exception ex)
            {
                Log.Error("Start fehlgeschlagen.", ex);
                MessageBox.Show("Spotify Lyrics Overlay konnte nicht gestartet werden:\n\n" + ex.Message + "\n\nDetails stehen in:\n" + Log.FilePath,
                    "Startfehler", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Error("Unbehandelter Fehler (UI).", e.Exception);
            _crashCount++;
            // Weiterlaufen statt abstürzen; bei Fehlerserien sauber beenden (Windows startet dann neu).
            e.Handled = _crashCount < 20;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _controller?.Dispose(); } catch { }
            try { _mutex?.ReleaseMutex(); } catch { }
            _mutex?.Dispose();
            Log.Info("Beendet.");
            base.OnExit(e);
        }
    }
}
