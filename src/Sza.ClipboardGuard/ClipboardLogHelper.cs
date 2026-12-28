namespace Sza.ClipboardGuard
{
    /// <summary>
    /// Privacy-safe logging helper for clipboard operations. Reports only coarse size classes
    /// and token outcome codes - never exact byte lengths or clipboard content.
    /// </summary>
    public static class ClipboardLogHelper
    {
        public const long ExtraSmallMaxBytes = 4096L;
        public const long SmallMaxBytes = 1048576L;       // 1 MiB
        public const long MediumMaxBytes = 67108864L;     // 64 MiB
        public const long LargeMaxBytes = 1073741824L;    // 1 GiB

        /// <summary>
        /// Coarse size bucket for a log line: <c>xs</c> (&lt;= 4096), <c>s</c> (&lt;= 1 MiB),
        /// <c>m</c> (&lt;= 64 MiB), <c>l</c> (&lt;= 1 GiB), <c>xl</c> (&gt; 1 GiB).
        /// </summary>
        public static string SizeClass(long bytes)
        {
            if (bytes <= ExtraSmallMaxBytes) return "xs";
            if (bytes <= SmallMaxBytes) return "s";
            if (bytes <= MediumMaxBytes) return "m";
            if (bytes <= LargeMaxBytes) return "l";
            return "xl";
        }

        /// <summary>Formats a privacy-safe token log line using a typed failure reason.</summary>
        public static string FormatEvent(string operation, string kind, long bytes, ClipboardFailureReason failureReason = ClipboardFailureReason.None)
            => FormatEvent(operation, kind, bytes, failureReason == ClipboardFailureReason.None ? "ok" : failureReason.ToString());

        /// <summary>Formats a privacy-safe token log line using a caller-supplied outcome token.</summary>
        public static string FormatEvent(string operation, string kind, long bytes, string outcomeCode)
        {
            string op = string.IsNullOrEmpty(operation) ? "unknown" : operation;
            string k = string.IsNullOrEmpty(kind) ? "none" : kind;
            string outcome = string.IsNullOrEmpty(outcomeCode) ? "ok" : outcomeCode;
            return "op=" + op + " kind=" + k + " size=" + SizeClass(bytes) + " outcome=" + outcome;
        }
    }
}
