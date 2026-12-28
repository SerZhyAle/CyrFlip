using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace CyrFlip
{
    /// <summary>
    /// Per-entry personal access circle secret state stored under DPAPI (<c>CurrentUser</c>) beside
    /// <see cref="ExchangeSecret"/>. Never placed in account JSON entries, exports, settings standards,
    /// support bundles, or logs.
    /// </summary>
    internal sealed class ExchangeCircleSecret
    {
        public string CircleId { get; set; } = "";
        public string CircleSecret { get; set; } = "";
        public uint Epoch { get; set; }
        public string EpochBoxHash { get; set; } = "";
        public List<string> EvictedDeviceIds { get; set; } = new List<string>();
        /// <summary>Device ids verified as circle members at the current or a previously accepted epoch.</summary>
        public List<string> VerifiedMemberIds { get; set; } = new List<string>();

        public ExchangeCircleSecret Clone() => new ExchangeCircleSecret
        {
            CircleId = CircleId,
            CircleSecret = CircleSecret,
            Epoch = Epoch,
            EpochBoxHash = EpochBoxHash,
            EvictedDeviceIds = new List<string>(EvictedDeviceIds),
            VerifiedMemberIds = new List<string>(VerifiedMemberIds),
        };

        /// <summary>Redacted representation: never prints <see cref="CircleId"/> or <see cref="CircleSecret"/>.</summary>
        public override string ToString()
            => "CircleState(epoch=" + Epoch.ToString(CultureInfo.InvariantCulture)
               + ",evicted=" + EvictedDeviceIds.Count.ToString(CultureInfo.InvariantCulture) + ")";
    }

    internal interface IExchangeCircleSecretStore
    {
        ExchangeCircleSecret? Load(string entryId);
        void Save(string entryId, ExchangeCircleSecret secret);
        void Delete(string entryId);
    }

    /// <summary>Lookup seam for per-entry circle secrets; swapped for an in-memory store in tests.</summary>
    internal static class ExchangeCircleSecrets
    {
        private static IExchangeCircleSecretStore? _override;

        public static IExchangeCircleSecretStore Current => _override ?? DpapiRegistryCircleSecretStore.Shared;

        internal static void Use(IExchangeCircleSecretStore? store) => _override = store;
    }

    /// <summary>
    /// Stores one DPAPI (<c>CurrentUser</c>) registry value per entry under
    /// <c>HKCU\Software\CyrFlip\ExchangeSecrets</c> using the <c>circle:</c> value-name prefix so it lives
    /// beside <see cref="DpapiRegistrySecretStore"/> without ever colliding with <c>&lt;entryId&gt;</c>.
    /// </summary>
    internal sealed class DpapiRegistryCircleSecretStore : IExchangeCircleSecretStore
    {
        public static readonly DpapiRegistryCircleSecretStore Shared = new DpapiRegistryCircleSecretStore();

        internal const string SubKey = @"Software\CyrFlip\ExchangeSecrets";
        internal const string ValuePrefix = "circle:";

        internal static string ValueName(string entryId) => ValuePrefix + entryId;

        public ExchangeCircleSecret? Load(string entryId)
        {
            if (string.IsNullOrEmpty(entryId)) return null;
            try
            {
                using (IRuntimeRegistryKey? key = RuntimeRegistry.User.OpenSubKey(SubKey))
                {
                    if (!(key?.GetValue(ValueName(entryId)) is string cipher) || cipher.Length == 0) return null;
                    byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(cipher), null, DataProtectionScope.CurrentUser);
                    try
                    {
                        var map = new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(plain)) as Dictionary<string, object>;
                        if (map == null) return null;
                        uint epoch = 0;
                        if (map.TryGetValue("e", out object? eObj))
                            ExchangeCircle.TryReadUInt32(eObj, out epoch);
                        var evicted = new List<string>();
                        if (map.TryGetValue("x", out object? xObj) && xObj is IList xList)
                        {
                            foreach (object item in xList)
                                if (item is string id && id.Length > 0) evicted.Add(id);
                        }
                        var members = new List<string>();
                        if (map.TryGetValue("m", out object? mObj) && mObj is IList mList)
                        {
                            foreach (object item in mList)
                                if (item is string id && id.Length > 0) members.Add(id);
                        }
                        return new ExchangeCircleSecret
                        {
                            CircleId = map.TryGetValue("id", out object? idObj) && idObj is string idStr ? idStr : "",
                            CircleSecret = map.TryGetValue("s", out object? sObj) && sObj is string sStr ? sStr : "",
                            Epoch = epoch,
                            EpochBoxHash = map.TryGetValue("h", out object? hObj) && hObj is string hStr ? hStr : "",
                            EvictedDeviceIds = evicted,
                            VerifiedMemberIds = members,
                        };
                    }
                    finally { Array.Clear(plain, 0, plain.Length); }
                }
            }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException || ex is ArgumentException
                                       || ex is InvalidOperationException || ex is System.IO.IOException)
            {
                return null;
            }
        }

        public void Save(string entryId, ExchangeCircleSecret secret)
        {
            if (string.IsNullOrEmpty(entryId)) return;
            if (secret == null) throw new ArgumentNullException(nameof(secret));
            var sb = new StringBuilder(256);
            sb.Append("{\"id\":");
            ExchangeJson.WriteString(sb, secret.CircleId ?? "");
            sb.Append(",\"s\":");
            ExchangeJson.WriteString(sb, secret.CircleSecret ?? "");
            sb.Append(",\"e\":").Append(secret.Epoch.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"h\":");
            ExchangeJson.WriteString(sb, secret.EpochBoxHash ?? "");
            sb.Append(",\"x\":[");
            if (secret.EvictedDeviceIds != null)
            {
                for (int i = 0; i < secret.EvictedDeviceIds.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    ExchangeJson.WriteString(sb, secret.EvictedDeviceIds[i]);
                }
            }
            sb.Append(']');
            if (secret.VerifiedMemberIds != null && secret.VerifiedMemberIds.Count > 0)
            {
                sb.Append(",\"m\":[");
                for (int i = 0; i < secret.VerifiedMemberIds.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    ExchangeJson.WriteString(sb, secret.VerifiedMemberIds[i]);
                }
                sb.Append(']');
            }
            sb.Append('}');
            byte[] plain = Encoding.UTF8.GetBytes(sb.ToString());
            try
            {
                byte[] cipher = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
                using (IRuntimeRegistryKey key = RuntimeRegistry.User.CreateSubKey(SubKey))
                    key.SetValue(ValueName(entryId), Convert.ToBase64String(cipher), RegistryValueKind.String);
            }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        public void Delete(string entryId)
        {
            if (string.IsNullOrEmpty(entryId)) return;
            try
            {
                using (IRuntimeRegistryKey? key = RuntimeRegistry.User.OpenSubKey(SubKey, true))
                    key?.DeleteValue(ValueName(entryId), false);
            }
            // Best-effort cleanup matching DpapiRegistrySecretStore.Delete: an absent, locked, or inaccessible value must not fail teardown.
            catch (Exception ex) when (ex is ArgumentException || ex is System.IO.IOException || ex is UnauthorizedAccessException) { }
        }
    }
}
