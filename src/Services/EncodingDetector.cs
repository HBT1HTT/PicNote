using System;
using System.IO;
using System.Text;

namespace PicNote.Services
{
    /// <summary>
    /// Detects text encoding from BOM and byte heuristics. Supports UTF-8/16/32 and GB18030 (GBK).
    /// </summary>
    public static class EncodingDetector
    {
        static EncodingDetector()
        {
            try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
        }

        public class DetectResult
        {
            public Encoding Encoding { get; set; }
            public string Name { get; set; }
            public bool HasBom { get; set; }
            public byte[] Bom { get; set; }
        }

        public static DetectResult Detect(string path)
        {
            byte[] head;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int len = (int)Math.Min(fs.Length, 65536);
                head = new byte[len];
                int read = 0;
                while (read < len)
                {
                    int n = fs.Read(head, read, len - read);
                    if (n == 0) break;
                    read += n;
                }
            }
            return Detect(head);
        }

        public static DetectResult Detect(byte[] data)
        {
            if (data == null || data.Length == 0)
                return Make(new UTF8Encoding(false), "UTF-8", false, null);

            // BOM checks (order matters: UTF-32 before UTF-16)
            if (Starts(data, 0x00, 0x00, 0xFE, 0xFF))
                return Make(new UTF32Encoding(true, false), "UTF-32 BE", true, new byte[] { 0x00, 0x00, 0xFE, 0xFF });
            if (Starts(data, 0xFF, 0xFE, 0x00, 0x00))
                return Make(new UTF32Encoding(false, false), "UTF-32 LE", true, new byte[] { 0xFF, 0xFE, 0x00, 0x00 });
            if (Starts(data, 0xEF, 0xBB, 0xBF))
                return Make(new UTF8Encoding(true), "UTF-8 with BOM", true, new byte[] { 0xEF, 0xBB, 0xBF });
            if (Starts(data, 0xFF, 0xFE))
                return Make(new UnicodeEncoding(false, false), "UTF-16 LE", true, new byte[] { 0xFF, 0xFE });
            if (Starts(data, 0xFE, 0xFF))
                return Make(new UnicodeEncoding(true, false), "UTF-16 BE", true, new byte[] { 0xFE, 0xFF });

            // UTF-16 without BOM: many zero bytes alternating
            if (LooksLikeUtf16LE(data))
                return Make(new UnicodeEncoding(false, false), "UTF-16 LE (no BOM)", false, null);
            if (LooksLikeUtf16BE(data))
                return Make(new UnicodeEncoding(true, false), "UTF-16 BE (no BOM)", false, null);

            // Strict UTF-8
            if (IsValidUtf8(data))
                return Make(new UTF8Encoding(false), "UTF-8", false, null);

            // GB18030 fallback (covers GBK / GB2312)
            try
            {
                var gb = Encoding.GetEncoding("GB18030");
                return Make(gb, "GB18030 (GBK)", false, null);
            }
            catch
            {
                return Make(Encoding.Default, "ANSI", false, null);
            }
        }

        static DetectResult Make(Encoding e, string name, bool bom, byte[] bytes)
        {
            return new DetectResult { Encoding = e, Name = name, HasBom = bom, Bom = bytes };
        }

        /// <summary>
        /// 检测文件主要使用的换行风格。返回 true 表示使用 CRLF（Windows 风格），
        /// false 表示 LF（Unix 风格）。保存时据此还原，避免无谓地改写用户文件格式。
        /// </summary>
        public static bool DetectCrLf(string path)
        {
            try
            {
                int crlf = 0, lf = 0;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var buf = new byte[65536];
                    int read, prev = -1;
                    while ((read = fs.Read(buf, 0, buf.Length)) > 0)
                    {
                        for (int i = 0; i < read; i++)
                        {
                            if (buf[i] == (byte)'\n')
                            {
                                if (prev == '\r') crlf++; else lf++;
                            }
                            prev = buf[i];
                        }
                    }
                }
                return crlf > lf;
            }
            catch
            {
                return true; // 检测失败时沿用 Windows 默认
            }
        }

        static bool Starts(byte[] d, params byte[] sig)
        {
            if (d.Length < sig.Length) return false;
            for (int i = 0; i < sig.Length; i++) if (d[i] != sig[i]) return false;
            return true;
        }

        static bool LooksLikeUtf16LE(byte[] d)
        {
            int n = Math.Min(d.Length, 512);
            if (n < 4) return false;
            int zerosEven = 0, zerosOdd = 0;
            for (int i = 0; i < n - 1; i += 2)
            {
                if (d[i + 1] == 0) zerosEven++;
                if (d[i] == 0) zerosOdd++;
            }
            return zerosEven > n / 8 && zerosEven > zerosOdd * 3;
        }

        static bool LooksLikeUtf16BE(byte[] d)
        {
            int n = Math.Min(d.Length, 512);
            if (n < 4) return false;
            int zerosEven = 0, zerosOdd = 0;
            for (int i = 0; i < n - 1; i += 2)
            {
                if (d[i] == 0) zerosEven++;
                if (d[i + 1] == 0) zerosOdd++;
            }
            // BE：高位字节为 0（ASCII 字符），即偶数位为 0；且必须显著多于低位为 0 的情况。
            return zerosEven > n / 8 && zerosEven > zerosOdd * 3;
        }

        static bool IsValidUtf8(byte[] d)
        {
            int i = 0;
            while (i < d.Length)
            {
                byte b = d[i];
                if (b < 0x80) { i++; continue; }
                int need;
                if (b >= 0xC2 && b <= 0xDF) need = 1;
                else if (b >= 0xE0 && b <= 0xEF) need = 2;
                else if (b >= 0xF0 && b <= 0xF4) need = 3;
                else return false;
                if (i + need >= d.Length) return false;
                for (int j = 1; j <= need; j++)
                    if ((d[i + j] & 0xC0) != 0x80) return false;
                i += need + 1;
            }
            return true;
        }

        public static string ReadAllText(string path, out DetectResult result)
        {
            result = Detect(path);
            byte[] bytes = File.ReadAllBytes(path);
            byte[] payload = bytes;
            if (result.HasBom && result.Bom != null && bytes.Length >= result.Bom.Length)
            {
                payload = new byte[bytes.Length - result.Bom.Length];
                Array.Copy(bytes, result.Bom.Length, payload, 0, payload.Length);
            }
            try { return result.Encoding.GetString(payload); }
            catch
            {
                result = Make(new UTF8Encoding(false), "UTF-8 (fallback)", false, null);
                return Encoding.UTF8.GetString(bytes);
            }
        }
    }
}
