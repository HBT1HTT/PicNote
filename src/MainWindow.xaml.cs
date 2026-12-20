using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PicNote.Models;
using PicNote.Services;

namespace PicNote
{
    public partial class MainWindow : Window
    {
        ObservableCollection<DocumentTab> _docs = new ObservableCollection<DocumentTab>();
        bool _isLight = false;
        double _zoom = 1.0;
        bool _suppressTextChanged = false;
        bool _wordWrap = true;
        System.Windows.Threading.DispatcherTimer _colorTimer;
        // 已订阅滚动同步的 ScrollViewer。关闭标签时需解除订阅并移除，
        // 否则关闭的标签页视觉树（RichTextBox + FlowDocument）会被永久引用而无法回收。
        HashSet<ScrollViewer> _hookedScroll = new HashSet<ScrollViewer>();
        // 最近一次已完成语法着色的文本。Editor_TextChanged 会把 doc.Text 同步为
        // 当前编辑器文本，因此不能用 doc.Text 判断是否需要重新着色。
        string _highlightedText = "";
        // 输入法（IME）组合态：中文/日文等输入法选字期间会进入组合态。
        // 此时若重建 FlowDocument 会强制结束组合，导致候选框里的拼音字母直接上屏。
        // 组合期间冻结语法高亮重建，待组合结束后再着色。
        int _imeCompositionDepth = 0;
        bool IsImeComposing { get { return _imeCompositionDepth > 0; } }

        void UnhookScroll(ScrollViewer sv)
        {
            if (sv == null) return;
            sv.ScrollChanged -= EditorScroll_ScrollChanged;
            _hookedScroll.Remove(sv);
        }

        /// <summary>解除所有滚动订阅（窗口关闭时调用）。</summary>
        void UnhookAllScroll()
        {
            foreach (var sv in _hookedScroll.ToArray())
            {
                try { sv.ScrollChanged -= EditorScroll_ScrollChanged; } catch { }
            }
            _hookedScroll.Clear();
        }

        static readonly string RecentPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PicNote", "recent.txt");

        public MainWindow()
        {
            InitializeComponent();
            Tabs.ItemsSource = _docs;
            TabStrip.ItemsSource = _docs;

            AllowDrop = true;
            Drop += MainWindow_Drop;
            DragOver += MainWindow_DragOver;
            PreviewKeyDown += MainWindow_PreviewKeyDown;

            // 跟踪输入法组合过程：在窗口级别监听，覆盖所有标签页动态创建的 RichTextBox。
            TextCompositionManager.AddTextInputStartHandler(this, OnTextInputStart);
            TextCompositionManager.AddTextInputUpdateHandler(this, OnTextInputUpdate);
            TextCompositionManager.AddTextInputHandler(this, OnTextInputEnd);

            _colorTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _colorTimer.Tick += ColorTimer_Tick;

            // 载入用户偏好设置
            AppSettings.Load();
            _isLight = AppSettings.IsLight;
            _wordWrap = AppSettings.WordWrap;
            ApplyThemeDictionary();
            Dispatcher.BeginInvoke(new Action(ApplyLineNumberVisibility), System.Windows.Threading.DispatcherPriority.Loaded);

            UpdateStatusBar();
            UpdateView();

            // 跟随系统主题：监听 Windows 颜色/主题变化
            SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
            Closed += (s, e) =>
            {
                SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
                TextCompositionManager.RemoveTextInputStartHandler(this, OnTextInputStart);
                TextCompositionManager.RemoveTextInputUpdateHandler(this, OnTextInputUpdate);
                TextCompositionManager.RemoveTextInputHandler(this, OnTextInputEnd);
                UnhookAllScroll();
                RemoveWindowHook();
                try { _colorTimer.Stop(); } catch { }
            };

            // 圆角窗口边框：最大化时改为直角，避免与屏幕边缘产生缝隙
            StateChanged += MainWindow_StateChanged;
            Dispatcher.BeginInvoke(new Action(UpdateWindowFrame), System.Windows.Threading.DispatcherPriority.Loaded);

            // 接管 WM_GETMINMAXINFO：修正无边框窗口最大化时超出屏幕的问题
            SourceInitialized += MainWindow_SourceInitialized;
        }

        void MainWindow_SourceInitialized(object sender, EventArgs e)
        {
            var helper = new System.Windows.Interop.WindowInteropHelper(this);
            var src = System.Windows.Interop.HwndSource.FromHwnd(helper.Handle);
            if (src == null) return;
            _hwndSource = src;
            src.AddHook(WndProc);
        }

        System.Windows.Interop.HwndSource _hwndSource;

        /// <summary>移除窗口消息钩子，避免窗口关闭后仍被回调。</summary>
        void RemoveWindowHook()
        {
            try { if (_hwndSource != null) { _hwndSource.RemoveHook(WndProc); _hwndSource = null; } }
            catch { }
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_GETMINMAXINFO)
            {
                FixMaximizeBounds(hwnd, lParam);
                handled = false;
            }
            return IntPtr.Zero;
        }

        void MainWindow_StateChanged(object sender, EventArgs e)
        {
            UpdateWindowFrame();
        }

        void UpdateWindowFrame()
        {
            bool maximized = WindowState == WindowState.Maximized;
            WindowFrame.CornerRadius = new CornerRadius(maximized ? 0 : 10);
            WindowFrame.BorderThickness = new Thickness(maximized ? 0 : 1);
            WindowFrame.Margin = new Thickness(0);
            // 内层标题栏与底栏需同步圆角，否则方形背景会盖住外框圆角。
            TitleBar.CornerRadius = new CornerRadius(maximized ? 0 : 9, maximized ? 0 : 9, 0, 0);
            BottomBar.CornerRadius = new CornerRadius(0, 0, maximized ? 0 : 9, maximized ? 0 : 9);
        }

        void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (AppSettings.ThemeMode != 0) return; // 非跟随模式不受系统变化影响
            if (e.Category != UserPreferenceCategory.General &&
                e.Category != UserPreferenceCategory.Color) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                bool want = AppSettings.ResolveIsLight();
                if (want == _isLight) return;
                _isLight = want;
                ApplyThemeDictionary();
                var doc = Current;
                if (doc != null) LoadTab(doc);
            }));
        }

        DocumentTab Current
        {
            get { return Tabs.SelectedItem as DocumentTab; }
        }

        RichTextBox Editor
        {
            get { return FindEditorInSelectedTab(); }
        }

        /// <summary>
        /// 定位当前标签页的内容宿主（PART_SelectedContentHost）。
        /// 不能用 "Content == SelectedItem" 匹配：TabItem 容器的标题 ContentPresenter
        /// 也满足该条件，会命中错误对象，导致编辑器内容始终为空。
        /// </summary>
        ContentPresenter FindSelectedContentHost()
        {
            var host = FindVisualChild<ContentPresenter>(Tabs, cp => cp.Name == "PART_SelectedContentHost");
            if (host != null) return host;

            // 回退：TabPanel 内的标题 ContentPresenter 名为 HeaderSiteHolder/其它名字，
            // 这里只取"不在 TabPanel 之下"的那个作为兜底。
            var presenter = FindVisualChild<ContentPresenter>(Tabs, cp => cp.Content == Tabs.SelectedItem);
            if (presenter == null) return null;
            if (IsInsideTabPanel(presenter)) return null;
            return presenter;
        }

        /// <summary>判断某元素是否位于标签头面板（TabPanel）之下。</summary>
        bool IsInsideTabPanel(DependencyObject element)
        {
            int guard = 0;
            var current = VisualTreeHelper.GetParent(element);
            while (current != null && guard++ < 64)
            {
                if (current is System.Windows.Controls.Primitives.TabPanel) return true;
                current = VisualTreeHelper.GetParent(current);
            }
            return false;
        }

        RichTextBox FindEditorInSelectedTab()
        {
            var presenter = FindSelectedContentHost();
            if (presenter == null) return null;
            return FindVisualChild<RichTextBox>(presenter);
        }

        TextBlock FindLineNumbers()
        {
            var presenter = FindSelectedContentHost();
            if (presenter == null) return null;
            return FindVisualChild<TextBlock>(presenter, tb => tb.Name == "LineNumbers");
        }

        Border FindLineNumberGutter()
        {
            var presenter = FindSelectedContentHost();
            if (presenter == null) return null;
            return FindVisualChild<Border>(presenter, b => (b.Tag as string) == "LineNumberGutter");
        }

        void ApplyLineNumberVisibility()
        {
            var vis = AppSettings.ShowLineNumbers ? Visibility.Visible : Visibility.Collapsed;
            var gutter = FindLineNumberGutter();
            if (gutter != null) gutter.Visibility = vis;
        }

        static T FindVisualChild<T>(DependencyObject parent, Func<T, bool> predicate = null) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed && (predicate == null || predicate(typed))) return typed;
                var found = FindVisualChild<T>(child, predicate);
                if (found != null) return found;
            }
            return null;
        }

        // ---------- Document load / display ----------

        void LoadTab(DocumentTab doc)
        {
            var editor = FindEditorInSelectedTab();
            if (editor == null) return;
            _suppressTextChanged = true;
            var flow = new FlowDocument();
            flow.FontFamily = new FontFamily("Consolas");
            flow.FontSize = AppSettings.FontSize * _zoom;
            flow.PagePadding = new Thickness(0);
            flow.TextAlignment = TextAlignment.Left;
            // Wide page width effectively disables wrapping inside the FlowDocument.
            flow.PageWidth = _wordWrap ? double.NaN : 100000;

            // Normalize CRLF to LF so TextRange.Text round-trips exactly.
            string text = (doc.Text ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            var tokens = AppSettings.SyntaxHighlight
                ? SyntaxHighlighter.Tokenize(text, doc.Format)
                : new List<Token> { new Token(text, null) };
            var para = new Paragraph();
            para.Margin = new Thickness(0);
            foreach (var token in tokens)
            {
                var parts = token.Value.Split('\n');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0) para.Inlines.Add(new LineBreak());
                    if (parts[i].Length > 0)
                    {
                        var run = new Run(parts[i]);
                        var brush = SyntaxHighlighter.ResolveBrush(token.BrushKey, Application.Current.Resources.MergedDictionaries[0]);
                        if (brush != null) run.Foreground = brush;
                        para.Inlines.Add(run);
                    }
                }
            }
            flow.Blocks.Add(para);
            if (para.Inlines.Count == 0) para.Inlines.Add(new Run(string.Empty));

            editor.Document = flow;
            _highlightedText = NormalizeNewlines(doc.Text);
            _suppressTextChanged = false;

            // Hook scroll sync for line numbers
            var sv = FindVisualChild<ScrollViewer>(editor);
            if (sv != null && !_hookedScroll.Contains(sv))
            {
                _hookedScroll.Add(sv);
                sv.ScrollChanged += EditorScroll_ScrollChanged;
            }

            UpdateLineNumbers(doc.Text);
            ApplyLineNumberVisibility();
            UpdateStatusBar();
        }

        void EditorScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            var tb = FindLineNumbers();
            if (tb == null) return;
            tb.RenderTransform = new TranslateTransform(0, -e.VerticalOffset);
        }

        void UpdateLineNumbers(string text)
        {
            var tb = FindLineNumbers();
            if (tb == null) return;
            int count = string.IsNullOrEmpty(text) ? 1 : text.Split('\n').Length;
            var sb = new StringBuilder();
            for (int i = 1; i <= count; i++) sb.Append(i).Append('\n');
            tb.Text = sb.ToString().TrimEnd('\n');
        }

        void SyncFromEditor()
        {
            var doc = Current;
            var editor = FindEditorInSelectedTab();
            if (doc == null || editor == null) return;
            var tr = new TextRange(editor.Document.ContentStart, editor.Document.ContentEnd);
            string t = tr.Text ?? string.Empty;
            // TextRange may include a trailing paragraph break; strip only that final one.
            if (t.EndsWith("\r\n")) t = t.Substring(0, t.Length - 2);
            else if (t.EndsWith("\n")) t = t.Substring(0, t.Length - 1);
            doc.Text = t;
        }

        // ---------- Events ----------

        void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            foreach (var d in _docs) d.IsSelected = ReferenceEquals(d, Tabs.SelectedItem);
            if (Tabs.SelectedItem == null) return;
            // Defer until the new tab's visual tree (ContentPresenter) is realized.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var doc = Current;
                if (doc != null) LoadTab(doc);
                var editor = FindEditorInSelectedTab();
                if (editor != null) editor.Focus();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        void Editor_SelectionChanged(object sender, RoutedEventArgs e)
        {
            UpdateCursorPosition();
        }

        void Editor_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            UpdateCursorPosition();
        }

        // ---------- IME composition tracking ----------
        // 中文等输入法在选字期间通过 TextComposition 事件进入组合态。
        // TextInputStart/Update 表示组合进行中，TextInput 表示组合已完成并上屏。
        void OnTextInputStart(object sender, TextCompositionEventArgs e) { _imeCompositionDepth++; }
        void OnTextInputUpdate(object sender, TextCompositionEventArgs e) { if (_imeCompositionDepth == 0) _imeCompositionDepth = 1; }
        void OnTextInputEnd(object sender, TextCompositionEventArgs e)
        {
            if (_imeCompositionDepth > 0) _imeCompositionDepth--;
            // 组合结束后再安排着色；若期间有新的组合开始，Tick 会再次让位。
            if (!IsImeComposing && !_suppressTextChanged)
            {
                _colorTimer.Stop();
                _colorTimer.Start();
            }
        }

        void Editor_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressTextChanged) return;
            var doc = Current;
            if (doc == null) return;
            SyncFromEditor();
            doc.IsDirty = true;
            UpdateLineNumbers(doc.Text);
            UpdateStatusBar();
            // 组合期间只同步文本与行号，不启动着色定时器：
            // 定时器触发的 LoadTab 会整体替换 Document，中断输入法组合。
            if (IsImeComposing) return;
            _colorTimer.Stop();
            _colorTimer.Start();
        }

        void ColorTimer_Tick(object sender, EventArgs e)
        {
            _colorTimer.Stop();
            // 输入法正在选字：让位，等组合结束（TextInput）后再着色。
            if (IsImeComposing)
            {
                _colorTimer.Start();
                return;
            }
            var doc = Current;
            var editor = FindEditorInSelectedTab();
            if (doc == null || editor == null) return;
            if (doc.Text.Length > 400000) return; // skip coloring for huge files

            // 若编辑器当前内容已与文档一致（例如刚切换标签后已完成着色），
            // 不再重建 FlowDocument —— 重建会清空撤销栈，使 Ctrl+Z 失效。
            string current = GetEditorText(editor);
            // 与「上次实际着色时的文本」比较，而不是与 doc.Text 比较：
            // Editor_TextChanged 已把 doc.Text 同步成当前文本，旧判断会恒等，
            // 导致输入后语法高亮不再刷新。
            if (current == _highlightedText) return;

            int caret = GetCaretOffset(editor);
            LoadTab(doc);
            SetCaretOffset(editor, Math.Min(caret, doc.Text.Length));
        }

        /// <summary>读取编辑器当前纯文本（去除 WPF 自动附加的末尾段落符）。</summary>
        string GetEditorText(RichTextBox editor)
        {
            if (editor == null) return null;
            try
            {
                var tr = new TextRange(editor.Document.ContentStart, editor.Document.ContentEnd);
                string t = tr.Text ?? "";
                if (t.EndsWith("\r\n")) t = t.Substring(0, t.Length - 2);
                else if (t.EndsWith("\n")) t = t.Substring(0, t.Length - 1);
                return t;
            }
            catch { return null; }
        }

        /// <summary>统一换行符为 LF，便于与编辑器内容比较。</summary>
        static string NormalizeNewlines(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r\n", "\n").Replace("\r", "\n");
        }

        int GetCaretOffset(RichTextBox editor)
        {
            try { return editor.Document.ContentStart.GetOffsetToPosition(editor.CaretPosition); }
            catch { return 0; }
        }

        void SetCaretOffset(RichTextBox editor, int offset)
        {
            try
            {
                var pos = editor.Document.ContentStart.GetPositionAtOffset(offset);
                if (pos != null) editor.CaretPosition = pos;
            }
            catch { }
        }

        void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var mods = Keyboard.Modifiers;
            if (mods == ModifierKeys.Control && e.Key == Key.N) { New_Click(null, null); e.Handled = true; }
            else if (mods == ModifierKeys.Control && e.Key == Key.O) { Open_Click(null, null); e.Handled = true; }
            else if (mods == ModifierKeys.Control && e.Key == Key.S) { Save_Click(null, null); e.Handled = true; }
            else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S) { SaveAs_Click(null, null); e.Handled = true; }
            else if (mods == ModifierKeys.Control && e.Key == Key.W) { CloseTab_Click(null, null); e.Handled = true; }
            else if (mods == ModifierKeys.Control && e.Key == Key.F) { Find_Click(null, null); e.Handled = true; }
            else if (mods == ModifierKeys.Control && (e.Key == Key.OemPlus || e.Key == Key.Add)) { ZoomIn_Click(null, null); e.Handled = true; }
            else if (mods == ModifierKeys.Control && e.Key == Key.Subtract) { ZoomOut_Click(null, null); e.Handled = true; }
            else if (mods == ModifierKeys.Control && e.Key == Key.D0) { ZoomReset_Click(null, null); e.Handled = true; }
        }

        void MainWindow_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void MainWindow_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            foreach (var f in files)
            {
                try
                {
                    if (!File.Exists(f)) continue;
                    var doc = DocumentTab.FromFile(f);
                    _docs.Add(doc);
                    Tabs.SelectedIndex = _docs.Count - 1;
                    AddRecent(f);
                }
                catch (Exception ex) { DialogWindow.Info(this, "打开失败", "打开失败：" + f + "\n" + ex.Message); }
            }
            UpdateView();
        }

        // ---------- File actions ----------

        DocumentTab CreateNewDocument()
        {
            var doc = DocumentTab.NewDocument();
            int untitled = _docs.Count(d => d.FilePath == null && d.DisplayName.StartsWith("新建文本文档"));
            if (untitled > 0) doc.DisplayName = "新建文本文档 (" + (untitled + 1) + ")";
            return doc;
        }

        void New_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = false;
            _docs.Add(CreateNewDocument());
            Tabs.SelectedIndex = _docs.Count - 1;
            UpdateView();
        }

        /// <summary>按路径打开文档（供命令行启动与单实例转发调用）。</summary>
        public void OpenPaths(IEnumerable<string> paths)
        {
            if (paths == null) return;
            int opened = 0;
            foreach (var f in paths)
            {
                try
                {
                    if (!File.Exists(f)) continue;
                    var doc = DocumentTab.FromFile(f);
                    _docs.Add(doc);
                    Tabs.SelectedIndex = _docs.Count - 1;
                    AddRecent(f);
                    opened++;
                }
                catch (Exception ex) { DialogWindow.Info(this, "打开失败", "打开失败：" + f + "\n" + ex.Message); }
            }
            if (opened > 0)
            {
                UpdateView();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var doc = Current;
                    if (doc != null) LoadTab(doc);
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
            else
            {
                App.Log("OpenPaths: no document opened (requested=" + paths.Count() + ")");
            }
        }

        void Open_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = false;
            var dlg = new OpenFileDialog
            {
                Title = "打开文本文件",
                Filter = "Text files|*.txt;*.md;*.markdown;*.json;*.jsonc;*.xml;*.xsd;*.xsl;*.csv;*.tsv;*.ini;*.cfg;*.conf;*.log;*.cs;*.js;*.ts;*.jsx;*.tsx;*.py;*.sql;*.yml;*.yaml;*.bat;*.cmd;*.css;*.html;*.htm;*.svg;*.env|All files|*.*",
                Multiselect = true
            };
            if (dlg.ShowDialog() != true) return;
            foreach (var f in dlg.FileNames)
            {
                try
                {
                    var doc = DocumentTab.FromFile(f);
                    _docs.Add(doc);
                    Tabs.SelectedIndex = _docs.Count - 1;
                    AddRecent(f);
                }
                catch (Exception ex) { DialogWindow.Info(this, "打开失败", "打开失败：" + f + "\n" + ex.Message); }
            }
            UpdateView();
        }

        void Save_Click(object sender, RoutedEventArgs e)
        {
            var doc = Current;
            if (doc == null) return;
            SyncFromEditor();
            if (string.IsNullOrEmpty(doc.FilePath)) { SaveAs_Click(null, null); return; }
            try { doc.Save(doc.FilePath); UpdateStatusBar(); }
            catch (Exception ex) { DialogWindow.Info(this, "保存失败", "保存失败：\n" + ex.Message); }
        }

        void SaveAs_Click(object sender, RoutedEventArgs e)
        {
            var doc = Current;
            if (doc == null) return;
            SyncFromEditor();
            var dlg = new SaveFileDialog
            {
                Title = "另存为",
                FileName = doc.FilePath == null ? "未命名.txt" : doc.DisplayName,
                Filter = "文本文件|*.txt|Markdown|*.md|JSON|*.json|XML|*.xml|CSV|*.csv|INI|*.ini|日志|*.log|所有文件|*.*",
                DefaultExt = ".txt"
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                doc.Save(dlg.FileName);
                doc.Format = FormatDetector.FromExtension(dlg.FileName);
                LoadTab(doc);
                UpdateStatusBar();
            }
            catch (Exception ex) { DialogWindow.Info(this, "保存失败", "保存失败：\n" + ex.Message); }
        }

        void CloseTab_Click(object sender, RoutedEventArgs e)
        {
            var doc = Current;
            if (doc == null) return;
            if (doc.IsDirty)
            {
                int r = DialogWindow.ConfirmYesNoCancel(this, "保存更改", "是否保存对 " + doc.DisplayName + " 的更改？");
                if (r == 0) return;
                if (r == 1) Save_Click(null, null);
            }
            int idx = Tabs.SelectedIndex;
            var closing = Current;
            UnhookScrollForDoc(closing);
            _docs.RemoveAt(idx);
            if (_docs.Count > 0) Tabs.SelectedIndex = Math.Min(idx, _docs.Count - 1);
            UpdateView();
        }

        /// <summary>解除指定文档所属编辑器的滚动订阅，避免关闭的标签页被永久引用。</summary>
        void UnhookScrollForDoc(DocumentTab doc)
        {
            if (doc == null) return;
            var presenter = FindSelectedContentHost();
            if (presenter == null) return;
            var editor = FindVisualChild<RichTextBox>(presenter);
            if (editor == null) return;
            var sv = FindVisualChild<ScrollViewer>(editor);
            UnhookScroll(sv);
        }

        void TabItem_Click(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is System.Windows.Shapes.Path) return;
            e.Handled = true;
            var fe = sender as FrameworkElement;
            var doc = fe?.DataContext as DocumentTab;
            if (doc != null) Tabs.SelectedItem = doc;
        }

        void TabClose_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var fe = sender as FrameworkElement;
            var doc = fe?.DataContext as DocumentTab;
            if (doc == null) return;
            if (doc.IsDirty)
            {
                int r = DialogWindow.ConfirmYesNoCancel(this, "保存更改", "是否保存对 " + doc.DisplayName + " 的更改？");
                if (r == 0) return;
                if (r == 1)
                {
                    int old = Tabs.SelectedIndex;
                    Tabs.SelectedIndex = _docs.IndexOf(doc);
                    Save_Click(null, null);
                    Tabs.SelectedIndex = old;
                }
            }
            int i = _docs.IndexOf(doc);
            if (i >= 0)
            {
                UnhookScrollForDoc(doc);
                _docs.RemoveAt(i);
            }
            UpdateView();
        }

        void Exit_Click(object sender, RoutedEventArgs e) { Close(); }

        // ---------- Edit / View ----------

        void Find_Click(object sender, RoutedEventArgs e)
        {
            FindBar.Visibility = Visibility.Visible;
            FindBox.Focus();
        }

        void CloseFind_Click(object sender, RoutedEventArgs e) { FindBar.Visibility = Visibility.Collapsed; }

        void FindBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { FindNext_Click(null, null); e.Handled = true; }
            if (e.Key == Key.Escape) { CloseFind_Click(null, null); e.Handled = true; }
        }

        void FindNext_Click(object sender, RoutedEventArgs e)
        {
            var editor = FindEditorInSelectedTab();
            if (editor == null || string.IsNullOrEmpty(FindBox.Text)) return;
            var doc = Current;
            if (doc == null) return;
            string text = doc.Text;
            int start = GetCaretOffset(editor);
            int idx = text.IndexOf(FindBox.Text, Math.Min(start + 1, text.Length), StringComparison.OrdinalIgnoreCase);
            if (idx < 0) idx = text.IndexOf(FindBox.Text, 0, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) { DialogWindow.Info(this, "查找", "未找到匹配内容。"); return; }
            var p1 = editor.Document.ContentStart.GetPositionAtOffset(idx);
            var p2 = editor.Document.ContentStart.GetPositionAtOffset(idx + FindBox.Text.Length);
            if (p1 != null && p2 != null)
            {
                editor.Selection.Select(p1, p2);
                editor.Focus();
            }
        }

        void SelectAll_Click(object sender, RoutedEventArgs e) { FindEditorInSelectedTab()?.SelectAll(); }
        void Copy_Click(object sender, RoutedEventArgs e) { var ed = FindEditorInSelectedTab(); if (ed != null) ed.Copy(); }
        void Paste_Click(object sender, RoutedEventArgs e) { var ed = FindEditorInSelectedTab(); if (ed != null) ed.Paste(); }

        // 仅替换主题字典，保留 Icons.xaml，确保矢量图标不被清除。
        void ApplyThemeDictionary()
        {
            var dict = Application.Current.Resources.MergedDictionaries;
            for (int i = dict.Count - 1; i >= 0; i--)
            {
                var src = dict[i].Source != null ? dict[i].Source.OriginalString : "";
                if (src.Contains("Themes/Dark.xaml") || src.Contains("Themes/Light.xaml"))
                    dict.RemoveAt(i);
            }
            dict.Add(new ResourceDictionary { Source = new Uri(_isLight ? "Themes/Light.xaml" : "Themes/Dark.xaml", UriKind.Relative) });
        }

        void Settings_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = false;
            var win = new SettingsWindow { Owner = this };
            win.ShowDialog();
            if (!win.Result) return;

            // 应用设置到当前窗口
            bool themeChanged = _isLight != AppSettings.IsLight;
            _isLight = AppSettings.IsLight;
            _wordWrap = AppSettings.WordWrap;
            if (themeChanged) ApplyThemeDictionary();

            // 行号显示
            ApplyLineNumberVisibility();

            // 应用到当前标签（字号 / 换行 / 语法高亮）
            var editor = FindEditorInSelectedTab();
            if (editor != null)
                editor.HorizontalScrollBarVisibility = _wordWrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            var cur = Current;
            if (cur != null) LoadTab(cur);
            UpdateStatusBar();
        }

        void Undo_Click(object sender, RoutedEventArgs e)
        {
            var editor = FindEditorInSelectedTab();
            if (editor != null && editor.CanUndo) editor.Undo();
        }

        void Redo_Click(object sender, RoutedEventArgs e)
        {
            var editor = FindEditorInSelectedTab();
            if (editor != null && editor.CanRedo) editor.Redo();
        }

        void ZoomIn_Click(object sender, RoutedEventArgs e)
        {
            _zoom = Math.Min(_zoom + 0.1, 3.0);
            ApplyZoom();
        }

        void ZoomOut_Click(object sender, RoutedEventArgs e)
        {
            _zoom = Math.Max(_zoom - 0.1, 0.5);
            ApplyZoom();
        }

        void ZoomReset_Click(object sender, RoutedEventArgs e)
        {
            _zoom = 1.0;
            ApplyZoom();
        }

        void ApplyZoom()
        {
            var doc = Current;
            if (doc != null) LoadTab(doc);
        }

        // ---------- Status / hints ----------

        void UpdateStatusBar()
        {
            var doc = Current;
            if (doc == null) return;
            StatusEncoding.Text = doc.Encoding?.Name ?? "UTF-8";
            StatusFormat.Text = FormatDetector.DisplayName(doc.Format);
            StatusChars.Text = (doc.Text?.Length ?? 0) + " 字符";
            StatusState.Text = doc.IsDirty ? "未保存" : "已保存";
            UpdateCursorPosition();
        }

        /// <summary>根据光标位置更新"行 N, 列 M"。</summary>
        void UpdateCursorPosition()
        {
            var editor = FindEditorInSelectedTab();
            var doc = Current;
            if (editor == null || doc == null) { StatusLine.Text = "行 1, 列 1"; return; }
            try
            {
                int offset = editor.Document.ContentStart.GetOffsetToPosition(editor.CaretPosition);
                string text = doc.Text ?? "";
                int line = 1, col = 1;
                int limit = Math.Min(offset, text.Length);
                for (int i = 0; i < limit; i++)
                {
                    if (text[i] == '\n') { line++; col = 1; }
                    else col++;
                }
                StatusLine.Text = "行 " + line + ", 列 " + col;
            }
            catch { StatusLine.Text = "行 1, 列 1"; }
        }

        void UpdateView()
        {
            bool hasDocs = _docs.Count > 0;
            WelcomePanel.Visibility = hasDocs ? Visibility.Collapsed : Visibility.Visible;
            EditorArea.Visibility = hasDocs ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------- Menu / recent / tab navigation ----------

        void MenuBtn_Click(object sender, RoutedEventArgs e)
        {
            MenuPopup.IsOpen = !MenuPopup.IsOpen;
            RecentPopup.IsOpen = false;
        }

        void RecentBtn_Click(object sender, RoutedEventArgs e)
        {
            BuildRecentList();
            RecentPopup.IsOpen = !RecentPopup.IsOpen;
            MenuPopup.IsOpen = false;
        }

        void BuildRecentList()
        {
            RecentList.Children.Clear();
            if (AppSettings.RecentCount == 0)
            {
                var t = new TextBlock { Text = "（最近文件功能已关闭，可在设置中开启）",
                                        Foreground = (Brush)FindResource("SubtleTextBrush"),
                                        FontSize = 12, Padding = new Thickness(14, 8, 14, 8) };
                RecentList.Children.Add(t);
                return;
            }
            var paths = ReadRecent();
            if (paths.Count == 0)
            {
                var t = new TextBlock { Text = "（暂无最近文件）", Foreground = (Brush)FindResource("SubtleTextBrush"),
                                        FontSize = 12, Padding = new Thickness(14, 8, 14, 8) };
                RecentList.Children.Add(t);
                return;
            }
            foreach (var p in paths)
            {
                var b = new Button { Style = (Style)FindResource("FlyItem") };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new TextBlock { Text = "▸", Margin = new Thickness(0, 0, 8, 0), Foreground = (Brush)FindResource("AccentBrush") });
                sp.Children.Add(new TextBlock { Text = Path.GetFileName(p) });
                sp.Children.Add(new TextBlock { Text = "  " + p, Foreground = (Brush)FindResource("SubtleTextBrush"), FontSize = 11 });
                b.Content = sp;
                b.Tag = p;
                b.Click += RecentFile_Click;
                RecentList.Children.Add(b);
            }
        }

        void RecentFile_Click(object sender, RoutedEventArgs e)
        {
            var p = (sender as Button)?.Tag as string;
            RecentPopup.IsOpen = false;
            if (string.IsNullOrEmpty(p) || !File.Exists(p))
            {
                DialogWindow.Info(this, "打开文件", "文件不存在，可能已被移动或删除。");
                return;
            }
            try
            {
                var doc = DocumentTab.FromFile(p);
                _docs.Add(doc);
                Tabs.SelectedIndex = _docs.Count - 1;
                AddRecent(p);
                UpdateView();
            }
            catch (Exception ex) { DialogWindow.Info(this, "打开失败", "打开失败：\n" + ex.Message); }
        }

        List<string> ReadRecent()
        {
            try
            {
                if (!File.Exists(RecentPath)) return new List<string>();
                return File.ReadAllLines(RecentPath).Where(l => !string.IsNullOrWhiteSpace(l)).Take(AppSettings.RecentCount).ToList();
            }
            catch { return new List<string>(); }
        }

        void AddRecent(string path)
        {
            if (AppSettings.RecentCount == 0) return; // 关闭时不记录
            try
            {
                var list = ReadRecent();
                list.RemoveAll(l => string.Equals(l, path, StringComparison.OrdinalIgnoreCase));
                list.Insert(0, path);
                Directory.CreateDirectory(Path.GetDirectoryName(RecentPath));
                File.WriteAllLines(RecentPath, list.Take(AppSettings.RecentCount));
            }
            catch { }
        }

        void OpenLast_Click(object sender, RoutedEventArgs e)
        {
            if (AppSettings.RecentCount == 0) { Open_Click(null, null); return; }
            var paths = ReadRecent();
            if (paths.Count == 0) { Open_Click(null, null); return; }
            RecentFile_Click(new Button { Tag = paths[0] }, null);
        }

        void PasteNew_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    var doc = CreateNewDocument();
                    doc.Text = Clipboard.GetText();
                    _docs.Add(doc);
                    Tabs.SelectedIndex = _docs.Count - 1;
                    UpdateView();
                }
                else
                {
                    DialogWindow.Info(this, "粘贴", "剪贴板中没有文本内容。");
                }
            }
            catch (Exception ex) { DialogWindow.Info(this, "粘贴失败", "粘贴失败：\n" + ex.Message); }
        }

        void PrevTab_Click(object sender, RoutedEventArgs e)
        {
            if (_docs.Count < 2) return;
            Tabs.SelectedIndex = (Tabs.SelectedIndex - 1 + _docs.Count) % _docs.Count;
        }

        void NextTab_Click(object sender, RoutedEventArgs e)
        {
            if (_docs.Count < 2) return;
            Tabs.SelectedIndex = (Tabs.SelectedIndex + 1) % _docs.Count;
        }

        void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is System.Windows.Controls.Control) return;
            if (e.OriginalSource is System.Windows.Shapes.Rectangle) return;
            try { DragMove(); } catch { }
        }

        // ---------- Window chrome ----------

        const int WM_GETMINMAXINFO = 0x0024;
        const int MONITOR_DEFAULTTONEAREST = 2;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct POINT { public int x; public int y; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct RECT { public int left, top, right, bottom; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public RECT rcMinTrackSize;
            public RECT rcMaxTrackSize;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        /// <summary>
        /// 无边框窗口（WindowStyle=None + AllowsTransparency）在最大化时，WPF 会把窗口撑到
        /// 整块显示器（含任务栏及屏幕外），导致边缘超出屏幕。这里接管 WM_GETMINMAXINFO，
        /// 把最大化尺寸与位置钳制到当前显示器的"工作区"，与原生窗口行为一致。
        /// </summary>
        void FixMaximizeBounds(IntPtr hwnd, IntPtr lParam)
        {
            IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return;

            var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetMonitorInfo(monitor, ref mi)) return;

            var mmi = (MINMAXINFO)System.Runtime.InteropServices.Marshal.PtrToStructure(
                lParam, typeof(MINMAXINFO));

            mmi.ptMaxPosition.x = mi.rcWork.left - mi.rcMonitor.left;
            mmi.ptMaxPosition.y = mi.rcWork.top - mi.rcMonitor.top;
            mmi.ptMaxSize.x = mi.rcWork.right - mi.rcWork.left;
            mmi.ptMaxSize.y = mi.rcWork.bottom - mi.rcWork.top;

            // 注意：fDeleteOld 必须为 false —— lParam 指向系统分配的内存，
            // 传 true 会尝试释放它，造成堆损坏。
            System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, lParam, false);
        }

        void Minimize_Click(object sender, RoutedEventArgs e) { WindowState = WindowState.Minimized; }
        void Maximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            MaxIcon.Data = (Geometry)FindResource(WindowState == WindowState.Maximized ? "IcoRestore" : "IcoMaximize");
        }
        void Close_Click(object sender, RoutedEventArgs e) { Close(); }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            foreach (var d in _docs)
            {
                if (!d.IsDirty) continue;
                int r = DialogWindow.ConfirmYesNoCancel(this, "保存更改", "是否保存对 " + d.DisplayName + " 的更改？");
                if (r == 0) { e.Cancel = true; return; }
                if (r == 1)
                {
                    int old = Tabs.SelectedIndex;
                    Tabs.SelectedIndex = _docs.IndexOf(d);
                    Save_Click(null, null);
                    Tabs.SelectedIndex = old;
                }
            }
            base.OnClosing(e);
        }
    }
}
