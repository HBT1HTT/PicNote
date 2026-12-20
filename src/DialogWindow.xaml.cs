using System.Windows;
using System.Windows.Media;

namespace PicNote
{
    public partial class DialogWindow : Window
    {
        // 0=取消/关闭, 1=主按钮, 2=次按钮
        public int ResultValue { get; private set; }
        public bool Result { get { return ResultValue == 1; } }

        public DialogWindow(string title, string message, string primaryText,
                            string secondaryText = null, bool useClearIcon = false,
                            string tertiaryText = null)
        {
            InitializeComponent();

            DialogTitle.Text = title;
            DialogMessage.Text = message;
            PrimaryButton.Content = primaryText;

            if (string.IsNullOrEmpty(secondaryText))
            {
                SecondaryButton.Visibility = Visibility.Collapsed;
                PrimaryButton.Width = 92;
            }
            else
            {
                SecondaryButton.Content = secondaryText;
            }

            if (string.IsNullOrEmpty(tertiaryText))
            {
                TertiaryButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                TertiaryButton.Content = tertiaryText;
                TertiaryButton.Visibility = Visibility.Visible;
            }

            if (useClearIcon)
            {
                DialogIcon.Data = (Geometry)FindResource("IcoClear");
            }
        }

        public static bool Confirm(Window owner, string title, string message,
                                   string okText = "确定", string cancelText = "取消",
                                   bool useClearIcon = false)
        {
            var dlg = new DialogWindow(title, message, okText, cancelText, useClearIcon)
            {
                Owner = owner
            };
            dlg.ShowDialog();
            return dlg.Result;
        }

        /// <summary>返回 0=取消, 1=是, 2=否。</summary>
        public static int ConfirmYesNoCancel(Window owner, string title, string message,
                                             string yesText = "是", string noText = "否",
                                             string cancelText = "取消")
        {
            var dlg = new DialogWindow(title, message, yesText, noText, false, cancelText)
            {
                Owner = owner
            };
            dlg.ShowDialog();
            return dlg.ResultValue;
        }

        public static void Info(Window owner, string title, string message)
        {
            var dlg = new DialogWindow(title, message, "知道了", null)
            {
                Owner = owner
            };
            dlg.ShowDialog();
        }

        void Primary_Click(object sender, RoutedEventArgs e)
        {
            ResultValue = 1;
            Close();
        }

        void Secondary_Click(object sender, RoutedEventArgs e)
        {
            ResultValue = 2;
            Close();
        }

        void Tertiary_Click(object sender, RoutedEventArgs e)
        {
            ResultValue = 0;
            Close();
        }

        void Window_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.OriginalSource is System.Windows.Controls.Control) return;
            try { DragMove(); } catch { }
        }
    }
}
