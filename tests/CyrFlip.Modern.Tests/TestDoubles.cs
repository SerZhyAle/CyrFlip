using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Win32;
using Sza.ClipboardGuard;

namespace CyrFlip.Modern.Tests
{
    internal static class ModernTestAssemblyInit
    {
        internal static string LogFolder { get; private set; } = "";

        [ModuleInitializer]
        internal static void Initialize()
        {
            LogFolder = Path.Combine(Path.GetTempPath(), "CyrFlipModernTests", "diagnostics-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(LogFolder);
            DiagnosticLog.OverrideFolder = LogFolder;
            // CYRFLP-0581: a test never starts the FileDO installed on this PC; FileEngineOpsTests bring a fake one.
            Environment.SetEnvironmentVariable("CYRFLIP_FILEDO_DISABLE", "1");
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try { Directory.Delete(LogFolder, recursive: true); } catch { }
            };
        }
    }

    /// <summary>In-memory registry isolate so tests never touch HKCU.</summary>
    internal sealed class FakeUserRegistry : IRuntimeRegistryKey
    {
        private readonly FakeUserRegistry _root;
        private readonly Dictionary<string, FakeUserRegistry> _children = new Dictionary<string, FakeUserRegistry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (object value, RegistryValueKind kind)> _values = new Dictionary<string, (object, RegistryValueKind)>();

        public FakeUserRegistry() => _root = this;
        private FakeUserRegistry(FakeUserRegistry root) => _root = root;

        public IRuntimeRegistryKey? OpenSubKey(string path, bool writable = false)
        {
            FakeUserRegistry key = this;
            foreach (string part in path.Split('\\'))
            {
                if (!key._children.TryGetValue(part, out FakeUserRegistry? next)) return null;
                key = next;
            }
            return key;
        }

        public IRuntimeRegistryKey CreateSubKey(string path)
        {
            FakeUserRegistry key = this;
            foreach (string part in path.Split('\\'))
            {
                if (!key._children.TryGetValue(part, out FakeUserRegistry? next))
                    key._children[part] = next = new FakeUserRegistry(_root);
                key = next;
            }
            return key;
        }

        public string[] GetValueNames() => _values.Keys.ToArray();
        public string[] GetSubKeyNames() => _children.Keys.ToArray();
        public object? GetValue(string name, object? fallback = null, RegistryValueOptions options = RegistryValueOptions.None)
            => _values.TryGetValue(name, out (object value, RegistryValueKind kind) entry) ? entry.value : fallback;
        public RegistryValueKind GetValueKind(string name) => _values[name].kind;
        public void SetValue(string name, object value, RegistryValueKind kind) => _values[name] = (value, kind);
        public void DeleteValue(string name, bool throwOnMissingValue = false) => _values.Remove(name);
        public void DeleteSubKey(string path, bool throwOnMissingSubKey = false) => DeleteSubKeyTree(path, throwOnMissingSubKey);
        public void DeleteSubKeyTree(string path, bool throwOnMissingSubKey = false)
        {
            int split = path.LastIndexOf('\\');
            FakeUserRegistry? parent = split < 0 ? this : (FakeUserRegistry?)OpenSubKey(path.Substring(0, split));
            parent?._children.Remove(path.Substring(split + 1));
        }
        public void Dispose() { }
    }

    /// <summary>In-memory clipboard isolate so no test opens the real Windows clipboard.</summary>
    internal sealed class FakeModernClipboard : IClipboardReader
    {
        private readonly Dictionary<uint, byte[]?> _formats = new Dictionary<uint, byte[]?>();
        public bool Locked { get; set; }
        public uint SequenceNumber { get; set; } = 1;
        public bool IsOpen { get; private set; }

        public FakeModernClipboard With(uint format, byte[]? data)
        {
            _formats[format] = data;
            return this;
        }

        public int CountFormats() => _formats.Count;
        public bool Open() { if (Locked) return false; IsOpen = true; return true; }
        public void Close() => IsOpen = false;
        public uint Sequence() => SequenceNumber;
        public bool IsAvailable(uint format) => format != 0 && _formats.ContainsKey(format);

        public ClipboardReadStatus Read(uint format, int maxBytes, out byte[]? data)
        {
            data = null;
            if (!_formats.TryGetValue(format, out byte[]? stored)) return ClipboardReadStatus.Failed;
            if (stored == null || stored.Length == 0) return ClipboardReadStatus.Empty;
            if (stored.Length > maxBytes) return ClipboardReadStatus.TooLarge;
            data = (byte[])stored.Clone();
            return ClipboardReadStatus.Ok;
        }
    }

    internal static class ModernTestHelpers
    {
        internal static string RepoRoot()
            => Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", ".."));

        internal static IDisposable IsolateRegistry(out FakeUserRegistry root)
        {
            var fake = new FakeUserRegistry();
            IRuntimeRegistryKey? previous = RuntimeRegistry.UserOverride.Value;
            RuntimeRegistry.UserOverride.Value = fake;
            root = fake;
            return new RegistryScope(previous);
        }

        internal static void RunOnSta(Action action, int timeoutMs = 120000)
        {
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { error = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(timeoutMs))
                throw new TimeoutException($"STA test worker timed out after {timeoutMs} ms.");
            if (error != null)
                throw new AggregateException(error);
        }

        private sealed class RegistryScope : IDisposable
        {
            private readonly IRuntimeRegistryKey? _previous;
            public RegistryScope(IRuntimeRegistryKey? previous) => _previous = previous;
            public void Dispose() => RuntimeRegistry.UserOverride.Value = _previous;
        }
    }
}
