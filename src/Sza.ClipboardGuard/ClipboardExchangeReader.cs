using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Sza.ClipboardGuard
{
    /// <summary>Kind selected by the exchange read-order reader (CLIPBOARD-GUARD 0.12 section 9 item S).</summary>
    public enum ClipboardExchangeKind
    {
        None = 0,
        File,
        Image,
        Text,
    }

    /// <summary>Which clipboard format supplied the payload.</summary>
    public enum ClipboardSourceFormat
    {
        None = 0,
        DropFiles,
        Png,
        DibV5,
        Dib,
        UnicodeText,
    }

    /// <summary>One clipboard value ready for exchange.</summary>
    public sealed class ClipboardExchangePayload
    {
        public ClipboardExchangeKind Kind { get; set; }
        public ClipboardSourceFormat SourceFormat { get; set; }
        public long ClearSize { get; set; }
        public byte[]? Bytes { get; set; }
        public string FilePath { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string MimeType { get; set; } = string.Empty;
        public long FileLastWriteUtcTicks { get; set; }

        public string KindToken
        {
            get
            {
                switch (Kind)
                {
                    case ClipboardExchangeKind.File: return "file";
                    case ClipboardExchangeKind.Image: return "image";
                    case ClipboardExchangeKind.Text: return "text";
                    default: return "none";
                }
            }
        }
    }

    /// <summary>Filesystem probe seam so file read-order rules are testable without touching disk.</summary>
    public interface IFileSystemProbe
    {
        bool DirectoryExists(string path);
        bool FileExists(string path);
        long GetFileLength(string path);
        long GetFileLastWriteUtcTicks(string path);
    }

    internal sealed class SystemFileSystemProbe : IFileSystemProbe
    {
        public static readonly IFileSystemProbe Instance = new SystemFileSystemProbe();

        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool FileExists(string path) => File.Exists(path);
        public long GetFileLength(string path) => new FileInfo(path).Length;
        public long GetFileLastWriteUtcTicks(string path) => new FileInfo(path).LastWriteTimeUtc.Ticks;
    }

    /// <summary>
    /// Exchange read-order reader (CLIPBOARD-GUARD 0.12 section 8 items M-P and section 9 item S).
    /// Reads in one open: (1) one regular file <c>CF_HDROP</c>, (2) image (<c>PNG</c>, <c>CF_DIBV5</c>, <c>CF_DIB</c>),
    /// (3) <c>CF_UNICODETEXT</c>. First present kind decides and is final. Privacy markers are not read (item M).
    /// </summary>
    public static class ClipboardExchangeReader
    {
        public const int MaxDropFilesBytes = 4 * 1024 * 1024;

        private static readonly Dictionary<string, string> MimeByExtension = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".txt"] = "text/plain",
            [".csv"] = "text/csv",
            [".htm"] = "text/html",
            [".html"] = "text/html",
            [".json"] = "application/json",
            [".xml"] = "application/xml",
            [".pdf"] = "application/pdf",
            [".zip"] = "application/zip",
            [".7z"] = "application/x-7z-compressed",
            [".gz"] = "application/gzip",
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".gif"] = "image/gif",
            [".webp"] = "image/webp",
            [".bmp"] = "image/bmp",
            [".svg"] = "image/svg+xml",
            [".mp3"] = "audio/mpeg",
            [".wav"] = "audio/wav",
            [".m4a"] = "audio/mp4",
            [".flac"] = "audio/flac",
            [".mp4"] = "video/mp4",
            [".mkv"] = "video/x-matroska",
            [".webm"] = "video/webm",
            [".mov"] = "video/quicktime",
            [".doc"] = "application/msword",
            [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            [".xls"] = "application/vnd.ms-excel",
            [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        };

        public static ClipboardOperationResult<ClipboardExchangePayload> Read(
            IClipboardReader reader,
            long capBytes,
            IClipboardImageCodec? imageCodec = null,
            ClipboardFormatIds? formats = null,
            IFileSystemProbe? fileSystem = null)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            IClipboardImageCodec codec = imageCodec ?? ClipboardImageCodec.Default;
            ClipboardFormatIds ids = formats ?? ClipboardFormatIds.Win32;
            IFileSystemProbe fs = fileSystem ?? SystemFileSystemProbe.Instance;

            ClipboardFailureReason? failure = null;
            List<string>? paths = null;
            ClipboardExchangePayload? payload = null;

            if (!reader.Open())
                return ClipboardOperationResult<ClipboardExchangePayload>.Fail(ClipboardFailureReason.ClipboardBusy);

            try
            {
                failure = ReadOpen(reader, capBytes, codec, ids, out paths, out payload);
            }
            finally
            {
                reader.Close();
            }

            if (failure.HasValue)
                return ClipboardOperationResult<ClipboardExchangePayload>.Fail(failure.Value);

            if (paths != null)
                return FromPath(paths, capBytes, fs);

            return payload != null
                ? ClipboardOperationResult<ClipboardExchangePayload>.Ok(payload)
                : ClipboardOperationResult<ClipboardExchangePayload>.Fail(ClipboardFailureReason.NothingToSend);
        }

        private static ClipboardFailureReason? ReadOpen(
            IClipboardReader reader,
            long capBytes,
            IClipboardImageCodec codec,
            ClipboardFormatIds ids,
            out List<string>? paths,
            out ClipboardExchangePayload? payload)
        {
            paths = null;
            payload = null;

            // 1. One regular file via CF_HDROP (inspected on disk only after clipboard closes).
            if (reader.IsAvailable(ClipboardFormats.CfHDrop)
                && reader.Read(ClipboardFormats.CfHDrop, MaxDropFilesBytes, out byte[]? drop) == ClipboardReadStatus.Ok
                && drop != null)
            {
                List<string> parsed = ParseDropFiles(drop);
                if (parsed.Count > 0)
                {
                    paths = parsed;
                    return null;
                }
            }

            // 2. Picture: PNG -> CF_DIBV5 -> CF_DIB. First present kind is final; never falls back to text.
            int cappedBytes = capBytes <= 0 ? 0 : (int)Math.Min(int.MaxValue, capBytes);
            ClipboardFailureReason? pictureFailure = null;

            if (ids.Png != 0 && reader.IsAvailable(ids.Png))
            {
                ClipboardReadStatus status = reader.Read(ids.Png, cappedBytes, out byte[]? png);
                if (status == ClipboardReadStatus.TooLarge) return ClipboardFailureReason.OverCap;
                if (status == ClipboardReadStatus.Ok && png != null)
                {
                    if (codec.IsValidPng(png))
                    {
                        payload = CreateImagePayload(png, ClipboardSourceFormat.Png);
                        return null;
                    }
                    pictureFailure = ClipboardFailureReason.Unconvertible;
                }
                else
                {
                    pictureFailure = PictureFailure(status);
                }
            }

            uint[] dibFormats = { ClipboardFormats.CfDibV5, ClipboardFormats.CfDib };
            ClipboardSourceFormat[] dibSources = { ClipboardSourceFormat.DibV5, ClipboardSourceFormat.Dib };
            for (int i = 0; i < dibFormats.Length; i++)
            {
                uint format = dibFormats[i];
                if (!reader.IsAvailable(format)) continue;

                ClipboardReadStatus status = reader.Read(format, cappedBytes, out byte[]? dib);
                if (status == ClipboardReadStatus.TooLarge) return ClipboardFailureReason.OverCap;
                if (status != ClipboardReadStatus.Ok || dib == null)
                {
                    if (!pictureFailure.HasValue) pictureFailure = PictureFailure(status);
                    continue;
                }

                byte[]? converted = codec.DibToPng(dib);
                if (converted == null)
                {
                    if (!pictureFailure.HasValue) pictureFailure = ClipboardFailureReason.Unconvertible;
                    continue;
                }
                if (converted.LongLength > capBytes) return ClipboardFailureReason.OverCap;

                payload = CreateImagePayload(converted, dibSources[i]);
                return null;
            }

            if (pictureFailure.HasValue) return pictureFailure.Value;

            // 3. Text: CF_UNICODETEXT bounded against cap before marshalling.
            if (reader.IsAvailable(ClipboardFormats.CfUnicodeText))
            {
                long utf16LimitLong = capBytes <= 0 ? 0L : Math.Min(int.MaxValue - 2L, capBytes * 2L + 2L);
                ClipboardReadStatus status = reader.Read(ClipboardFormats.CfUnicodeText, (int)utf16LimitLong, out byte[]? raw);
                if (status == ClipboardReadStatus.TooLarge) return ClipboardFailureReason.OverCap;
                if (status == ClipboardReadStatus.Ok && raw != null)
                {
                    string text = Encoding.Unicode.GetString(raw, 0, raw.Length & ~1);
                    int nul = text.IndexOf('\0');
                    if (nul >= 0) text = text.Substring(0, nul);
                    if (text.Length > 0)
                    {
                        byte[] utf8 = Encoding.UTF8.GetBytes(NormalizeLineEndsToLf(text));
                        if (utf8.LongLength > capBytes) return ClipboardFailureReason.OverCap;
                        payload = new ClipboardExchangePayload
                        {
                            Kind = ClipboardExchangeKind.Text,
                            SourceFormat = ClipboardSourceFormat.UnicodeText,
                            Bytes = utf8,
                            ClearSize = utf8.LongLength,
                        };
                        return null;
                    }
                }
            }

            return null;
        }

        private static ClipboardFailureReason PictureFailure(ClipboardReadStatus status)
            => status == ClipboardReadStatus.Failed ? ClipboardFailureReason.OwnerDidNotRender : ClipboardFailureReason.Unconvertible;

        private static ClipboardExchangePayload CreateImagePayload(byte[] png, ClipboardSourceFormat source)
            => new ClipboardExchangePayload
            {
                Kind = ClipboardExchangeKind.Image,
                SourceFormat = source,
                Bytes = png,
                ClearSize = png.LongLength,
                MimeType = "image/png",
            };

        private static ClipboardOperationResult<ClipboardExchangePayload> FromPath(List<string> paths, long capBytes, IFileSystemProbe fs)
        {
            if (paths.Count != 1)
                return ClipboardOperationResult<ClipboardExchangePayload>.Fail(ClipboardFailureReason.SeveralObjects);

            string path = paths[0];
            try
            {
                if (fs.DirectoryExists(path))
                    return ClipboardOperationResult<ClipboardExchangePayload>.Fail(ClipboardFailureReason.SeveralObjects);
                if (!fs.FileExists(path))
                    return ClipboardOperationResult<ClipboardExchangePayload>.Fail(ClipboardFailureReason.NothingToSend);

                long length = fs.GetFileLength(path);
                if (length < 1)
                    return ClipboardOperationResult<ClipboardExchangePayload>.Fail(ClipboardFailureReason.NothingToSend);
                if (length > capBytes)
                    return ClipboardOperationResult<ClipboardExchangePayload>.Fail(ClipboardFailureReason.OverCap);

                string fileName = Path.GetFileName(path);
                string ext = Path.GetExtension(path);
                return ClipboardOperationResult<ClipboardExchangePayload>.Ok(new ClipboardExchangePayload
                {
                    Kind = ClipboardExchangeKind.File,
                    SourceFormat = ClipboardSourceFormat.DropFiles,
                    ClearSize = length,
                    FilePath = path,
                    Name = WireName(fileName),
                    MimeType = GuessMimeType(ext),
                    FileLastWriteUtcTicks = fs.GetFileLastWriteUtcTicks(path),
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)
            {
                return ClipboardOperationResult<ClipboardExchangePayload>.Fail(ClipboardFailureReason.NothingToSend);
            }
        }

        public static string NormalizeLineEndsToLf(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('\r') < 0) return text ?? string.Empty;
            return text.Replace("\r\n", "\n").Replace('\r', '\n');
        }

        public static string NormalizeLineEndsToCrlf(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        }

        public static string WireName(string name)
        {
            if (name == null) return "file";
            var sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                sb.Append(c < 0x20 || c == 0x7F || c == '/' || c == '\\' ? '_' : c);
            }

            string clean = sb.ToString().Trim();
            if (clean.Length == 0 || clean == "." || clean == "..") clean = "file";

            while (Encoding.UTF8.GetByteCount(clean) > 255)
            {
                string ext = Path.GetExtension(clean);
                string stem = Path.GetFileNameWithoutExtension(clean);
                if (stem.Length <= 1 || ext.Length > 40)
                {
                    clean = clean.Substring(0, clean.Length - 1);
                    continue;
                }
                clean = stem.Substring(0, stem.Length - 1) + ext;
            }
            return clean;
        }

        public static List<string> ParseDropFiles(byte[] block)
        {
            var list = new List<string>();
            if (block == null || block.Length < 20) return list;

            int offset = BitConverter.ToInt32(block, 0);
            bool wide = BitConverter.ToInt32(block, 16) != 0;
            if (offset < 20 || offset >= block.Length) return list;

            int step = wide ? 2 : 1;
            int start = offset;
            while (start + step <= block.Length)
            {
                int end = start;
                while (end + step <= block.Length && (wide ? BitConverter.ToChar(block, end) != '\0' : block[end] != 0))
                    end += step;
                if (end == start) break;
                list.Add(wide
                    ? Encoding.Unicode.GetString(block, start, end - start)
                    : Encoding.Default.GetString(block, start, end - start));
                start = end + step;
            }
            return list;
        }

        public static byte[] BuildDropFiles(params string[] paths)
        {
            if (paths == null || paths.Length == 0)
                throw new ArgumentException("At least one path is required.", nameof(paths));

            byte[] names = Encoding.Unicode.GetBytes(string.Join("\0", paths) + "\0\0");
            byte[] block = new byte[20 + names.Length];
            block[0] = 20; // pFiles
            block[16] = 1; // fWide
            Buffer.BlockCopy(names, 0, block, 20, names.Length);
            return block;
        }

        public static string GuessMimeType(string extension)
            => MimeByExtension.TryGetValue(extension ?? string.Empty, out string? mime)
                ? mime
                : "application/octet-stream";

        public static string ExtensionForMimeType(string mimeType)
        {
            foreach (KeyValuePair<string, string> pair in MimeByExtension)
                if (string.Equals(pair.Value, mimeType ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                    return pair.Key;
            return string.Empty;
        }
    }
}
