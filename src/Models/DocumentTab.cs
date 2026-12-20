using System;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using PicNote.Services;

namespace PicNote.Models
{
    public class DocumentTab : INotifyPropertyChanged
    {
        private bool _dirty;
        private bool _isSelected;
        private string _displayName;

        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string name) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }

        public string FilePath { get; set; }
        public string Text { get; set; }
        public EncodingDetector.DetectResult Encoding { get; set; }
        public TextFormat Format { get; set; }
        public int CaretOffset { get; set; }

        public string DisplayName
        {
            get { return _displayName; }
            set { _displayName = value; Raise(nameof(DisplayName)); }
        }

        public bool IsDirty
        {
            get { return _dirty; }
            set
            {
                if (_dirty == value) return;
                _dirty = value;
                Raise(nameof(IsDirty));
                Raise(nameof(DirtyVisibility));
            }
        }

        public Visibility DirtyVisibility
        {
            get { return IsDirty ? Visibility.Visible : Visibility.Collapsed; }
        }

        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                Raise(nameof(IsSelected));
            }
        }

        public static DocumentTab NewDocument()
        {
            return new DocumentTab
            {
                FilePath = null,
                DisplayName = "新建文本文档",
                Text = string.Empty,
                Encoding = new EncodingDetector.DetectResult
                {
                    Encoding = new UTF8Encoding(false),
                    Name = "UTF-8",
                    HasBom = false,
                    Bom = null
                },
                Format = TextFormat.Plain,
                IsDirty = false
            };
        }

        public static DocumentTab FromFile(string path)
        {
            string text = EncodingDetector.ReadAllText(path, out var enc);
            return new DocumentTab
            {
                FilePath = path,
                DisplayName = Path.GetFileName(path),
                Text = text,
                Encoding = enc,
                Format = FormatDetector.FromExtension(path),
                UseCrLf = EncodingDetector.DetectCrLf(path),
                IsDirty = false
            };
        }

        public void Save(string path)
        {
            // 保留原始换行风格：编辑器内部统一为 LF，若原文件是 CRLF 则写回 CRLF，
            // 否则会把用户的 LF 文件改写成 CRLF，造成无谓的格式变更。
            string text = Text ?? string.Empty;
            if (UseCrLf) text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");

            File.WriteAllText(path, text, Encoding.Encoding);
            FilePath = path;
            DisplayName = Path.GetFileName(path);
            IsDirty = false;
        }

        /// <summary>保存时使用 CRLF 换行（依据原文件检测结果或用户显式保存）。</summary>
        public bool UseCrLf { get; set; }
    }
}
