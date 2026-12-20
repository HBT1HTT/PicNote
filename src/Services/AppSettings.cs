using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace PicNote.Services
{
    /// <summary>
    /// 用户偏好设置，持久化到 %LOCALAPPDATA%\PicNote\settings.txt。
    /// 键=值文本格式，便于离线读写与人工核对。
    /// ThemeMode: 0=跟随系统, 1=深色, 2=浅色；RecentCount: 0=关闭最近文件。
    /// </summary>
    public static class AppSettings
    {
        static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PicNote");
        static readonly string Path_ = Path.Combine(Dir, "settings.txt");

        public static int ThemeMode { get; set; } = 0;      // 0=跟随系统, 1=深色, 2=浅色
        public static bool IsLight { get; set; } = false;   // 当前生效值（由 ThemeMode 解析）
        public static int FontSize { get; set; } = 13;
        public static bool WordWrap { get; set; } = true;
        public static bool SyntaxHighlight { get; set; } = true;
        public static bool ShowLineNumbers { get; set; } = true;
        public static int RecentCount { get; set; } = 12;   // 0=关闭

        /// <summary>读取 Windows 应用主题是否为浅色（AppsUseLightTheme: 1=浅色, 0=深色）。</summary>
        public static bool SystemUsesLightTheme()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = key?.GetValue("AppsUseLightTheme");
                    return v is int i && i == 1;
                }
            }
            catch { return false; }
        }

        /// <summary>根据 ThemeMode 解析出当前是否浅色主题。</summary>
        public static bool ResolveIsLight()
        {
            if (ThemeMode == 2) return true;
            if (ThemeMode == 1) return false;
            return SystemUsesLightTheme(); // 跟随系统
        }

        public static void Load()
        {
            try
            {
                if (!File.Exists(Path_)) { IsLight = ResolveIsLight(); return; }
                var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in File.ReadAllLines(Path_))
                {
                    if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    kv[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                bool b; int n; string s;
                if (kv.TryGetValue("ThemeMode", out s) && int.TryParse(s, out n)) ThemeMode = Math.Max(0, Math.Min(2, n));
                else if (kv.TryGetValue("IsLight", out s) && bool.TryParse(s, out b)) ThemeMode = b ? 2 : 1; // 兼容旧配置
                if (kv.TryGetValue("FontSize", out s) && int.TryParse(s, out n)) FontSize = Math.Max(8, Math.Min(28, n));
                if (kv.TryGetValue("WordWrap", out s) && bool.TryParse(s, out b)) WordWrap = b;
                if (kv.TryGetValue("SyntaxHighlight", out s) && bool.TryParse(s, out b)) SyntaxHighlight = b;
                if (kv.TryGetValue("ShowLineNumbers", out s) && bool.TryParse(s, out b)) ShowLineNumbers = b;
                if (kv.TryGetValue("RecentCount", out s) && int.TryParse(s, out n)) RecentCount = Math.Max(0, Math.Min(50, n));
                IsLight = ResolveIsLight();
            }
            catch { IsLight = ResolveIsLight(); /* 配置损坏时使用默认值，不影响启动 */ }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var lines = new[]
                {
                    "# PicNote settings",
                    "ThemeMode=" + ThemeMode,
                    "IsLight=" + IsLight,
                    "FontSize=" + FontSize,
                    "WordWrap=" + WordWrap,
                    "SyntaxHighlight=" + SyntaxHighlight,
                    "ShowLineNumbers=" + ShowLineNumbers,
                    "RecentCount=" + RecentCount
                };
                File.WriteAllLines(Path_, lines);
            }
            catch { }
        }
    }
}
