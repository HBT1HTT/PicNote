using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using PicNote.Services;

namespace PicNote
{
    public partial class App : Application
    {
        static readonly string LogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PicNote", "startup.log");

        SingleInstance _instance;
        MainWindow _mainWindow;

        public App()
        {
            DispatcherUnhandledException += App_DispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        }

        internal static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
                File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss") + " " + msg + Environment.NewLine);
            }
            catch { }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            Log("OnStartup begin args=" + string.Join("|", e.Args ?? new string[0]));
            base.OnStartup(e);

            var files = ExtractFileArgs(e.Args);

            // 单实例：已有实例在运行时，把文件转发过去并退出
            _instance = new SingleInstance();
            if (!_instance.IsPrimary)
            {
                Log("Secondary instance, forwarding " + files.Count + " file(s)");
                bool forwarded = false;
                if (files.Count > 0)
                {
                    forwarded = _instance.TryForwardToPrimary(files);
                }
                else
                {
                    // 无文件参数：仅唤起已有实例的窗口（相当于点击任务栏图标）
                    forwarded = _instance.ActivatePrimary();
                }
                _instance.Dispose();
                _instance = null;
                if (forwarded)
                {
                    Shutdown();
                    return;
                }
                // 转发失败（主实例正忙或管道异常）：退回为独立实例打开文档，
                // 保证用户要打开的文件不会丢失。
                Log("Forward failed, falling back to standalone instance");
            }

            // 仅主实例启动监听器；回退实例不再争用管道名。
            // 先建立监听并置位就绪事件，再创建窗口，避免次实例转发早于监听就绪。
            if (_instance != null)
            {
                _instance.StartServer(
                    paths =>
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            Log("Received forwarded file(s): " + string.Join(", ", paths));
                            if (_mainWindow == null) return;
                            _mainWindow.OpenPaths(paths);
                            ActivateMainWindow();
                        }));
                    },
                    () =>
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            Log("Received activate request");
                            ActivateMainWindow();
                        }));
                    },
                    msg => Log("PIPE: " + msg));
            }

            // 自绘主窗口（不走 StartupUri，以便注入启动文件）
            _mainWindow = new MainWindow();
            MainWindow = _mainWindow;
            _mainWindow.Show();

            if (files.Count > 0)
            {
                Log("Opening " + files.Count + " file(s): " + string.Join(", ", files));
                _mainWindow.OpenPaths(files);
            }

            Log("OnStartup end, windows=" + Windows.Count);
        }

        /// <summary>从命令行参数中提取要打开的文件路径。</summary>
        static List<string> ExtractFileArgs(string[] args)
        {
            var result = new List<string>();
            if (args == null) return result;
            foreach (var raw in args)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string path = raw.Trim().Trim('"');
                // 开关参数：以 - 开头且不是已存在的文件。
                // 注意不能无条件跳过 "/" 开头 —— Windows 上 "/dir/file.txt" 会被
                // 解析为当前盘根目录下的合法路径。
                try
                {
                    if (File.Exists(path)) { result.Add(Path.GetFullPath(path)); continue; }
                }
                catch { }
                if (path.StartsWith("-")) continue;
            }
            return result;
        }

        /// <summary>将主窗口置前并聚焦（用于单实例转发或唤起）。</summary>
        void ActivateMainWindow()
        {
            if (_mainWindow == null) return;
            if (_mainWindow.WindowState == WindowState.Minimized)
                _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Show();
            _mainWindow.Activate();
            _mainWindow.Topmost = true;
            _mainWindow.Topmost = false;
            _mainWindow.Focus();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { if (_instance != null) _instance.Dispose(); } catch { }
            Log("OnExit code=" + e.ApplicationExitCode);
            base.OnExit(e);
        }

        void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log("DISPATCHER EXCEPTION: " + e.Exception);
            DialogWindow.Info(null, "PicNote 错误", "PicNote error:\n" + e.Exception.Message);
            e.Handled = true;
        }

        void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Log("DOMAIN EXCEPTION: " + e.ExceptionObject);
        }
    }
}
