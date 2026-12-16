using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace CyrFlip
{
    /// <summary>Protocol modes supported by CyrFlip's built-in translator.</summary>
    internal static class TranslateServerModes
    {
        public const string Ollama = "ollama";
        public const string OpenAi = "openai";

        public static string Normalize(string? value)
            => string.Equals((value ?? "").Trim(), OpenAi, StringComparison.OrdinalIgnoreCase)
                ? OpenAi
                : Ollama;

        public static bool IsOpenAi(string? value)
            => string.Equals(Normalize(value), OpenAi, StringComparison.Ordinal);
    }

    internal interface ITranslateSecretStore
    {
        string Load();
        void Save(string secret);
        void Delete();
        bool HasSecret();
    }

    /// <summary>Local DPAPI-protected store for the optional translator server access key; swapped in tests.</summary>
    internal static class TranslateSecrets
    {
        private static ITranslateSecretStore? _override;

        public static ITranslateSecretStore Current => _override ?? DpapiTranslateSecretStore.Shared;

        internal static void Use(ITranslateSecretStore? store) => _override = store;
    }

    /// <summary>
    /// Stores the optional translator server access key under <c>HKCU\Software\CyrFlip\TranslateSecrets</c>
    /// protected with Windows DPAPI (<c>CurrentUser</c>). Never exported in settings files or logged.
    /// </summary>
    internal sealed class DpapiTranslateSecretStore : ITranslateSecretStore
    {
        public static readonly DpapiTranslateSecretStore Shared = new DpapiTranslateSecretStore();

        private const string SubKey = @"Software\CyrFlip\TranslateSecrets";
        private const string ValueName = "AccessKey";

        public string Load()
        {
            try
            {
                using IRuntimeRegistryKey? key = RuntimeRegistry.User.OpenSubKey(SubKey);
                if (!(key?.GetValue(ValueName) is string cipher) || cipher.Length == 0) return "";
                byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(cipher), null, DataProtectionScope.CurrentUser);
                try
                {
                    var map = new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(plain)) as Dictionary<string, object>;
                    if (map == null) return "";
                    return map.TryGetValue("k", out object? k) && k is string ks ? ks.Trim() : "";
                }
                finally { Array.Clear(plain, 0, plain.Length); }
            }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException || ex is ArgumentException
                                       || ex is InvalidOperationException || ex is System.IO.IOException)
            {
                return "";
            }
        }

        public bool HasSecret() => Load().Length > 0;

        public void Save(string secret)
        {
            string trimmed = (secret ?? "").Trim();
            if (trimmed.Length == 0)
            {
                Delete();
                return;
            }
            byte[] plain = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(
                new Dictionary<string, object> { ["k"] = trimmed }));
            try
            {
                byte[] cipher = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
                using IRuntimeRegistryKey key = RuntimeRegistry.User.CreateSubKey(SubKey);
                key.SetValue(ValueName, Convert.ToBase64String(cipher), RegistryValueKind.String);
            }
            finally { Array.Clear(plain, 0, plain.Length); }
        }

        public void Delete()
        {
            try
            {
                using IRuntimeRegistryKey? key = RuntimeRegistry.User.OpenSubKey(SubKey, true);
                key?.DeleteValue(ValueName, false);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                TranslateLog.Log("secret delete failed: " + ex.GetType().Name);
            }
        }
    }
}
