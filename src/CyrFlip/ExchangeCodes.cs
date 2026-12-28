using System.Collections.Generic;

namespace CyrFlip
{
    /// <summary>
    /// The codes of <c>DEVICE-EXCHANGE</c> item CZ: the wire reasons of 7.10 and the classes a program names
    /// itself. A code is for the log and the details line; a person reads the table's text
    /// (<see cref="ExchangeMessages"/>). Nothing here ever carries a secret.
    /// </summary>
    internal static class ExchangeCodes
    {
        // ---- wire reasons (7.10) ----
        public const string BadCredentials = "bad-credentials";
        public const string DeviceRevoked = "device-revoked";
        public const string SignedOut = "signed-out";
        public const string VersionUnsupported = "version-unsupported";
        public const string TlsRequired = "tls-required";
        public const string IdCollision = "id-collision";
        public const string Capacity = "capacity";
        public const string Unavailable = "unavailable";
        public const string RateLimited = "rate-limited";
        public const string LimitReached = "limit-reached";
        public const string NotPermitted = "not-permitted";
        // the settings standard (DEVICE-EXCHANGE 1.12, item EP)
        public const string NotFound = "not-found";
        public const string InvalidPayload = "invalid-payload";
        public const string AppIdMismatch = "app-id-mismatch";
        public const string VersionIncompatible = "version-incompatible";
        // the notes of an account (DEVICE-EXCHANGE 1.13, item FL): resolved by item FJ, never shown as a failure
        public const string NoteConflict = "note-conflict";

        // ---- local classes (item CZ, kind "local") ----
        public const string Unreachable = "unreachable";
        public const string Unanswered = "unanswered";
        public const string TlsFailed = "tls-failed";
        public const string CertificateChanged = "certificate-changed";
        public const string CertificateNotNamed = "certificate-not-named";
        public const string EmptyCredential = "empty-credential";
        public const string FormatUnsupported = "format-unsupported";
        public const string SealedFailed = "sealed-failed";

        // ---- states and results ----
        public const string ClipboardEmpty = "clipboard-empty";
        public const string ServerNoE2e = "server-no-e2e";
        public const string E2eMissing = "e2e-missing";
        public const string NoOtherDevice = "no-other-device";
        public const string KeyChanged = "key-changed";

        // ---- this program's own (not in the table; each maps to a row or to a sentence of the clipboard page) ----
        /// <summary>No pin and Windows does not trust the chain: the person has not accepted the fingerprint.</summary>
        public const string CertificateUntrusted = "certificate-untrusted";
        /// <summary>The server's <c>welcome</c> lists no <c>clipboard</c> (item BV): nothing is asked of it.</summary>
        public const string ServerNoClipboard = "server-no-clipboard";
        /// <summary>No other device of the account can open a protected value (item DG).</summary>
        public const string NoRecipient = "no-recipient";
        /// <summary>The clipboard holds nothing that can be sent (CLIPBOARD-GUARD item O).</summary>
        public const string NothingToSend = "nothing-to-send";
        /// <summary>Several files or a folder (item BU).</summary>
        public const string SeveralObjects = "several-objects";
        /// <summary>The program that owns the clipboard did not render in time (CLIPBOARD-GUARD item N).</summary>
        public const string OwnerTimeout = "owner-timeout";
        /// <summary>Another program holds the clipboard open.</summary>
        public const string ClipboardBusy = "clipboard-busy";
        /// <summary>One operation at a time (CLIPBOARD-GUARD item N).</summary>
        public const string OperationRunning = "operation-running";
        public const string Cancelled = "cancelled";
        public const string TransferFailed = "transfer-failed";
        /// <summary>The value arrived, but its size or SHA-256 differs from the server's members (item BY).</summary>
        public const string Damaged = "damaged";
        public const string PlaceFailed = "place-failed";
        /// <summary>The file on disk changed between the hash and the send.</summary>
        public const string SourceChanged = "source-changed";
        /// <summary>No account entry that can take part (none, or only guests and entries asking for the password).</summary>
        public const string NoAccounts = "no-accounts";
        /// <summary>A value too large to receive on this computer (memory for a text or picture).</summary>
        public const string TooLarge = "too-large";
        /// <summary>The private device key of the entry is gone (item DF): the entry cannot seal or open and must be added again.</summary>
        public const string KeyLost = "key-lost";
        /// <summary>The server's <c>welcome</c> lists no <c>settings</c> (item EO): the standard's frames are never sent.</summary>
        public const string ServerNoSettings = "server-no-settings";
        /// <summary>A save was sent and the stream closed before its answer (item ER): whether it was stored is not known.</summary>
        public const string SaveUnconfirmed = "save-unconfirmed";
        /// <summary>The server's <c>welcome</c> lists <c>sealed</c> but no <c>notes</c> (item FI): no notes frame is sent.</summary>
        public const string ServerNoNotes = "server-no-notes";
        /// <summary>This device's own directory record lacks the role <c>notes</c>: it was signed in before the notes sync (S0105 A1).</summary>
        public const string NotesRoleMissing = "notes-role-missing";

        // ---- remote schedule (DEVICE-EXCHANGE 1.15, item FU) ----
        public const string Declined = "declined";
        public const string Unsupported = "unsupported";
        public const string PinRequired = "pin-required";
        public const string Timeout = "timeout";

        /// <summary>The wire reasons of 7.10 this program tells apart; anything else is a generic refusal.</summary>
        private static readonly HashSet<string> WireReasons = new HashSet<string>
        {
            BadCredentials, DeviceRevoked, SignedOut, VersionUnsupported, TlsRequired, IdCollision, Capacity,
            Unavailable, RateLimited, LimitReached, NotPermitted,
            NotFound, InvalidPayload, AppIdMismatch, VersionIncompatible, NoteConflict,
        };

        public static bool IsKnownWireReason(string reason) => WireReasons.Contains(reason);

        /// <summary>Whether a refusal of a <c>hello</c> means the entry must be signed in again (items I and AT).</summary>
        public static bool AsksForPassword(string code)
            => code == BadCredentials || code == DeviceRevoked || code == SignedOut;

        public static ExchangeSignInState SignInStateOf(string code)
        {
            switch (code)
            {
                case SignedOut: return ExchangeSignInState.SignedOut;
                case DeviceRevoked: return ExchangeSignInState.DeviceRemoved;
                case BadCredentials: return ExchangeSignInState.BadCredentials;
                default: return ExchangeSignInState.Ok;
            }
        }
    }
}
