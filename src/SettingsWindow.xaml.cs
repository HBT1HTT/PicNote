using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using PicNote.Services;

namespace PicNote
{
    public partial class SettingsWindow : Window
    {
        int _fontSize;
        int _recentCount;
        bool _result = false;

        public SettingsWindow()
        {
            InitializeComponent();

            // 载入当前设置到控件
            ThemeCombo.SelectedIndex = AppSettings.ThemeMode; // 0=跟随系统 1=深色 2=浅色
            _fontSize = AppSettings.FontSize;
            FontSizeLabel.Text = _fontSize.ToString();
            WrapCheck.IsChecked = AppSettings.WordWrap;
            SyntaxCheck.IsChecked = AppSettings.SyntaxHighlight;
            LineNumCheck.IsChecked = AppSettings.ShowLineNumbers;
            _recentCount = AppSettings.RecentCount;
            string[] recentOpts = { "关", "5", "10", "12", "20", "30" };
            int idx = Array.IndexOf(recentOpts, _recentCount == 0 ? "关" : _recentCount.ToString());
            RecentCombo.SelectedIndex = idx >= 0 ? idx : 3;
        }

        public bool Result { get { return _result; } }

        void FontDown_Click(object sender, RoutedEventArgs e)
        {
            _fontSize = Math.Max(8, _fontSize - 1);
            FontSizeLabel.Text = _fontSize.ToString();
        }

        void FontUp_Click(object sender, RoutedEventArgs e)
        {
            _fontSize = Math.Min(28, _fontSize + 1);
            FontSizeLabel.Text = _fontSize.ToString();
        }

        void ClearRecent_Click(object sender, RoutedEventArgs e)
        {
            if (!DialogWindow.Confirm(this,
                    "清空最近文件",
                    "确定要清空最近文件列表吗？此操作不可撤销。",
                    "清空", "取消", true)) return;

            try
            {
                var p = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PicNote", "recent.txt");
                if (File.Exists(p)) File.WriteAllText(p, string.Empty);
                ClearStatus.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                DialogWindow.Info(this, "清空失败", "清空失败：\n" + ex.Message);
            }
        }

        void OK_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.ThemeMode = ThemeCombo.SelectedIndex; // 0=跟随系统 1=深色 2=浅色
            AppSettings.IsLight = AppSettings.ResolveIsLight();
            AppSettings.FontSize = _fontSize;
            AppSettings.WordWrap = WrapCheck.IsChecked == true;
            AppSettings.SyntaxHighlight = SyntaxCheck.IsChecked == true;
            AppSettings.ShowLineNumbers = LineNumCheck.IsChecked == true;
            string rc = (RecentCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString();
            if (rc == "关") AppSettings.RecentCount = 0;
            else if (int.TryParse(rc, out int n)) AppSettings.RecentCount = n;
            AppSettings.Save();
            _result = true;
            Close();
        }

        void Cancel_Click(object sender, RoutedEventArgs e) { _result = false; Close(); }
        void Close_Click(object sender, RoutedEventArgs e) { _result = false; Close(); }

        void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is System.Windows.Controls.Control) return;
            if (e.OriginalSource is System.Windows.Shapes.Rectangle) return;
            try { DragMove(); } catch { }
        }
    }
}
