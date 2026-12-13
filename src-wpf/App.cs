using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Markup;

[assembly: AssemblyTitle("Claude Guard")]
[assembly: AssemblyProduct("Claude Guard")]
[assembly: AssemblyDescription("Standalone US AI Environment & Claude Safe Launcher")]
[assembly: AssemblyVersion("3.0.0.0")]
[assembly: AssemblyFileVersion("3.0.0.0")]

namespace ClaudeGuardStudio
{
    public class StudioApp : Application
    {
        private static Mutex singleInstanceMutex;

        [STAThread]
        public static void Main(string[] args)
        {
            if (args != null && args.Length > 0 && args[0] == "--selftest")
            {
                var snap = new AuditSnapshot();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var lines = new System.Collections.Concurrent.ConcurrentBag<string>();
                AuditEngine.RunAllChecksAsync(snap, r =>
                {
                    lines.Add(string.Format("[{0,-4}] {1,-10} ({2,4}ms) | {3}", r.Level, r.Key, r.ElapsedMs, r.Detail));
                }).GetAwaiter().GetResult();
                sw.Stop();
                string report = "TOTAL_MS=" + sw.ElapsedMilliseconds + "\r\n" + string.Join("\r\n", lines);
                Directory.CreateDirectory(AuditEngine.DataDir);
                File.WriteAllText(Path.Combine(AuditEngine.DataDir, "selftest.txt"), report, System.Text.Encoding.UTF8);
                return;
            }

            bool createdNew;
            singleInstanceMutex = new Mutex(true, "Local\\ClaudeGuardStudio_WPF_SingleInstance", out createdNew);
            if (!createdNew)
            {
                MessageBox.Show(
                    "Claude Guard Studio 已在运行中（请查看右下角系统托盘图标）。",
                    "已在运行",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var app = new StudioApp();
            app.RegisterGlobalExceptionHandlers();
            app.LoadEmbeddedTheme();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var win = new MainWindow();
            app.MainWindow = win;
            app.Run(win);
            GC.KeepAlive(singleInstanceMutex);
        }

        private void RegisterGlobalExceptionHandlers()
        {
            this.DispatcherUnhandledException += (s, e) =>
            {
                LogCrash("DispatcherUnhandledException", e.Exception);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                LogCrash("AppDomain.UnhandledException", e.ExceptionObject as Exception);
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                LogCrash("UnobservedTaskException", e.Exception);
                e.SetObserved();
            };
        }

        public static void LogCrash(string source, Exception ex)
        {
            try
            {
                string logDir = Path.Combine(CoreManager.AppRoot, "data", "logs");
                Directory.CreateDirectory(logDir);
                string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}\r\n\r\n",
                    DateTime.Now, source, ex != null ? ex.ToString() : "(null)");
                File.AppendAllText(Path.Combine(logDir, "crash.log"), line, System.Text.Encoding.UTF8);
            }
            catch { }
        }

        private void LoadEmbeddedTheme()
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var stream = asm.GetManifestResourceStream("Theme.xaml"))
            {
                if (stream == null) throw new InvalidOperationException("Embedded Theme.xaml resource missing.");
                var dict = (ResourceDictionary)XamlReader.Load(stream);
                this.Resources.MergedDictionaries.Add(dict);
            }
        }
    }
}
