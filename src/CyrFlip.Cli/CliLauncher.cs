using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CyrFlip.Cli
{
    /// <summary>
    /// Pure helper logic and Win32 seams for the console-subsystem <c>cyrflip.com</c> launcher (CYRFLP-0235):
    /// Win32 argument quoting, sibling executable discovery across direct folders/symlinks/hardlinks with
    /// self-recursion protection, detached-launch detection, and non-inheriting detached process start.
    /// </summary>
    internal static class CliLauncher
    {
        internal static readonly string[] CandidateExeNames = { "CyrFlip.exe", "CyrFlip_x86.exe" };

        internal const int ExitLaunchFailed = 1;
        internal const int ExitNotFound = 11;
        internal const int ExitStopped = 16;

        /// <summary>
        /// Bare <c>cyrflip</c> and fire-and-forget tray-starting legacy tokens become the long-lived tray process
        /// when CyrFlip is not yet running and never write command output; launch them detached so the shell returns.
        /// </summary>
        internal static bool ShouldLaunchDetached(string[]? args)
        {
            if (args == null || args.Length == 0)
                return true;
            string first = args[0] ?? "";
            return first.Equals("/launcher-settings", StringComparison.OrdinalIgnoreCase)
                || first.Equals("/clipboard-send", StringComparison.OrdinalIgnoreCase)
                || first.Equals("/clipboard-get", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Formats <paramref name="args"/> into a Windows command-line string that <c>CommandLineToArgvW</c>
        /// and the MSVC CRT parse back into the exact same array.
        /// </summary>
        internal static string BuildArguments(string[]? args)
        {
            if (args == null || args.Length == 0)
                return "";
            var sb = new StringBuilder();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                AppendQuotedArgument(sb, args[i] ?? "");
            }
            return sb.ToString();
        }

        internal static void AppendQuotedArgument(StringBuilder sb, string arg)
        {
            if (arg.Length == 0)
            {
                sb.Append("\"\"");
                return;
            }

            bool needsQuotes = false;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\v' || c == '\r' || c == '"')
                {
                    needsQuotes = true;
                    break;
                }
            }

            if (!needsQuotes)
            {
                sb.Append(arg);
                return;
            }

            sb.Append('"');
            int index = 0;
            while (index < arg.Length)
            {
                char c = arg[index++];
                if (c == '\\')
                {
                    int slashes = 1;
                    while (index < arg.Length && arg[index] == '\\')
                    {
                        slashes++;
                        index++;
                    }

                    if (index == arg.Length)
                    {
                        sb.Append('\\', slashes * 2);
                    }
                    else if (arg[index] == '"')
                    {
                        sb.Append('\\', slashes * 2 + 1);
                        sb.Append('"');
                        index++;
                    }
                    else
                    {
                        sb.Append('\\', slashes);
                    }
                }
                else if (c == '"')
                {
                    sb.Append("\\\"");
                }
                else
                {
                    sb.Append(c);
                }
            }
            sb.Append('"');
        }

        internal static string? ResolveTargetExe(string? selfPath)
            => ResolveTargetExe(selfPath, File.Exists, TryGetFinalPath, EnumerateHardlinks, AreSameFile);

        /// <summary>
        /// Finds <c>CyrFlip.exe</c> (or <c>CyrFlip_x86.exe</c>) beside the launcher, following symlinks and
        /// hardlinks (such as WinGet links in <c>%LOCALAPPDATA%\Microsoft\WinGet\Links</c>) while refusing any
        /// candidate that resolves to the launcher file itself.
        /// </summary>
        internal static string? ResolveTargetExe(
            string? selfPath,
            Func<string, bool> fileExists,
            Func<string, string?> resolveFinalPath,
            Func<string, IEnumerable<string>> enumerateHardlinks,
            Func<string, string, bool> isSameFile)
        {
            if (string.IsNullOrWhiteSpace(selfPath))
                return null;

            string normalizedSelf = NormalizePath(selfPath!);
            var dirs = new List<string>();
            var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddDirectoryOf(string? path)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && seenDirs.Add(dir!))
                    dirs.Add(dir!);
            }

            AddDirectoryOf(selfPath);
            string? finalPath = resolveFinalPath(selfPath!);
            AddDirectoryOf(finalPath);
            foreach (string link in enumerateHardlinks(finalPath ?? selfPath!))
                AddDirectoryOf(link);

            foreach (string dir in dirs)
            {
                foreach (string name in CandidateExeNames)
                {
                    string candidate = Path.Combine(dir, name);
                    if (!fileExists(candidate))
                        continue;
                    if (string.Equals(NormalizePath(candidate), normalizedSelf, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (isSameFile(selfPath!, candidate))
                        continue;
                    return candidate;
                }
            }

            return null;
        }

        internal static string StripExtendedPrefix(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                return @"\" + path.Substring(7);
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                return path.Substring(4);
            return path;
        }

        private static string NormalizePath(string path)
        {
            try { return Path.GetFullPath(StripExtendedPrefix(path)); }
            catch (Exception) { return path; }
        }

        // ------------------------------------------------------------------ Win32 interop

        private const uint FileShareAll = 0x00000001 | 0x00000002 | 0x00000004;
        private const uint OpenExisting = 3;
        private const uint FileFlagBackupSemantics = 0x02000000;
        private const int ErrorMoreData = 234;
        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

#pragma warning disable CS0649
        [StructLayout(LayoutKind.Sequential)]
        private struct BY_HANDLE_FILE_INFORMATION
        {
            public uint dwFileAttributes;
            public uint ftCreationTimeLow;
            public uint ftCreationTimeHigh;
            public uint ftLastAccessTimeLow;
            public uint ftLastAccessTimeHigh;
            public uint ftLastWriteTimeLow;
            public uint ftLastWriteTimeHigh;
            public uint dwVolumeSerialNumber;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint nNumberOfLinks;
            public uint nFileIndexHigh;
            public uint nFileIndexLow;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string? lpReserved;
            public string? lpDesktop;
            public string? lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }
#pragma warning restore CS0649

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
            uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            IntPtr hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(
            IntPtr hFile, out BY_HANDLE_FILE_INFORMATION lpFileInformation);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFileNameW(
            string lpFileName, uint dwFlags, ref uint stringLength, StringBuilder linkName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindNextFileNameW(
            IntPtr hFindStream, ref uint stringLength, StringBuilder linkName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindClose(IntPtr hFindFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessW(
            string? lpApplicationName, StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
            uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

        internal static string? TryGetFinalPath(string path)
        {
            IntPtr handle = CreateFileW(path, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
            if (handle == IntPtr.Zero || handle == InvalidHandleValue)
                return null;
            try
            {
                var sb = new StringBuilder(512);
                uint len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
                if (len == 0)
                    return null;
                if (len >= sb.Capacity)
                {
                    sb.EnsureCapacity((int)len + 1);
                    len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
                    if (len == 0 || len >= sb.Capacity)
                        return null;
                }
                return StripExtendedPrefix(sb.ToString(0, (int)len));
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        internal static bool AreSameFile(string pathA, string pathB)
        {
            if (string.Equals(NormalizePath(pathA), NormalizePath(pathB), StringComparison.OrdinalIgnoreCase))
                return true;

            IntPtr handleA = CreateFileW(pathA, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
            if (handleA == IntPtr.Zero || handleA == InvalidHandleValue)
                return false;
            try
            {
                IntPtr handleB = CreateFileW(pathB, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
                if (handleB == IntPtr.Zero || handleB == InvalidHandleValue)
                    return false;
                try
                {
                    if (!GetFileInformationByHandle(handleA, out BY_HANDLE_FILE_INFORMATION infoA))
                        return false;
                    if (!GetFileInformationByHandle(handleB, out BY_HANDLE_FILE_INFORMATION infoB))
                        return false;
                    return infoA.dwVolumeSerialNumber == infoB.dwVolumeSerialNumber
                        && infoA.nFileIndexHigh == infoB.nFileIndexHigh
                        && infoA.nFileIndexLow == infoB.nFileIndexLow;
                }
                finally
                {
                    CloseHandle(handleB);
                }
            }
            finally
            {
                CloseHandle(handleA);
            }
        }

        internal static IEnumerable<string> EnumerateHardlinks(string path)
        {
            var results = new List<string>();
            string full = NormalizePath(path);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || root!.StartsWith(@"\\", StringComparison.Ordinal))
                return results;
            string drivePrefix = root.TrimEnd('\\');

            uint len = 512;
            var sb = new StringBuilder((int)len);
            IntPtr find = FindFirstFileNameW(full, 0, ref len, sb);
            if (find == InvalidHandleValue && Marshal.GetLastWin32Error() == ErrorMoreData)
            {
                sb = new StringBuilder((int)len + 1);
                find = FindFirstFileNameW(full, 0, ref len, sb);
            }
            if (find == IntPtr.Zero || find == InvalidHandleValue)
                return results;

            try
            {
                while (true)
                {
                    if (sb.Length > 0)
                        results.Add(drivePrefix + sb.ToString());

                    len = (uint)sb.Capacity;
                    sb.Clear();
                    bool ok = FindNextFileNameW(find, ref len, sb);
                    if (!ok && Marshal.GetLastWin32Error() == ErrorMoreData)
                    {
                        sb = new StringBuilder((int)len + 1);
                        ok = FindNextFileNameW(find, ref len, sb);
                    }
                    if (!ok)
                        break;
                }
            }
            finally
            {
                FindClose(find);
            }

            return results;
        }

        /// <summary>
        /// Starts <paramref name="exePath"/> without inheriting standard handles so redirected stdout/stderr pipes
        /// owned by a caller or shell close immediately when the launcher exits.
        /// </summary>
        internal static bool TryStartDetached(string exePath, string arguments)
        {
            var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
            string commandLine = arguments.Length > 0
                ? "\"" + exePath + "\" " + arguments
                : "\"" + exePath + "\"";
            var cmdBuf = new StringBuilder(commandLine);
            if (!CreateProcessW(exePath, cmdBuf, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out PROCESS_INFORMATION pi))
                return false;
            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            return true;
        }
    }
}
