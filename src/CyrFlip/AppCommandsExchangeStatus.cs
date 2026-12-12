using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CyrFlip
{
    /// <summary>
    /// Pure handler for the <c>exchange status</c> base remote verb (REMOTE-CONTROL 0.15 rules 6 and 29, ticket CYRFLP-0179):
    /// reports whether CyrFlip is connected to an exchange server, which server, since when (UTC), and which exchange
    /// functions are enabled. Never exposes device tokens, private keys, passwords, or trusted keys.
    /// </summary>
    internal static class AppCommandsExchangeStatus
    {
        public static AppCommandResponse Build(
            AppConfig config,
            IReadOnlyDictionary<string, RemoteStreamState> states,
            IReadOnlyDictionary<string, DateTime?> connectedSinceUtc,
            Func<string, string> T)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (states == null) throw new ArgumentNullException(nameof(states));
            if (connectedSinceUtc == null) throw new ArgumentNullException(nameof(connectedSinceUtc));
            if (T == null) throw new ArgumentNullException(nameof(T));

            var accounts = new List<Dictionary<string, object>>();
            bool anyConnected = false;
            string connectedServer = "";
            string firstServer = "";
            DateTime? earliestUtc = null;

            foreach (ExchangeAccountEntry entry in config.ExchangeClipboardAccounts)
            {
                string server = entry.Address;
                if (firstServer.Length == 0 && server.Length > 0)
                    firstServer = server;

                RemoteStreamState? streamState = states.TryGetValue(entry.Id, out RemoteStreamState s) ? s : (RemoteStreamState?)null;
                bool entryConnected = config.EnableExchangeClipboard && !entry.NeedsSignIn && streamState == RemoteStreamState.Online;
                DateTime? entrySince = entryConnected && connectedSinceUtc.TryGetValue(entry.Id, out DateTime? dt) ? dt : null;
                string sinceText = entrySince.HasValue ? FormatUtc(entrySince.Value) : "";

                if (entryConnected)
                {
                    anyConnected = true;
                    if (connectedServer.Length == 0 && server.Length > 0)
                        connectedServer = server;
                    if (entrySince.HasValue && (!earliestUtc.HasValue || entrySince.Value < earliestUtc.Value))
                        earliestUtc = entrySince.Value;
                }

                accounts.Add(new Dictionary<string, object>
                {
                    ["label"] = ExchangeClipboardService.LabelOf(entry),
                    ["server"] = server,
                    ["connected"] = entryConnected,
                    ["state"] = StateToken(config.EnableExchangeClipboard, entry, streamState),
                    ["sinceUtc"] = sinceText,
                    ["features"] = entry.Features.ToArray(),
                });
            }

            // Every function goes through the module: with it off none is on, whatever the function's own switch remembers.
            var functions = new List<string>();
            if (config.EnableExchangeClipboard)
            {
                functions.Add("clipboard");
                if (NotesSyncGate.Live(config)) functions.Add("notes-sync");
                if (config.RemoteCommandsListen) functions.Add("remote-control");
                if (config.ExchangeClipboardAccounts.Any(ExchangeSettingsStandardService.Offered)) functions.Add("settings-standard");
            }

            string effectiveServer = anyConnected ? connectedServer : firstServer;
            string effectiveSince = anyConnected && earliestUtc.HasValue ? FormatUtc(earliestUtc.Value) : "";

            var data = new Dictionary<string, object>
            {
                ["connected"] = anyConnected,
                ["moduleOn"] = config.EnableExchangeClipboard,
                ["server"] = effectiveServer,
                ["sinceUtc"] = effectiveSince,
                ["functions"] = functions.ToArray(),
                ["accounts"] = accounts.ToArray(),
            };

            string message = anyConnected
                ? Localization.Format(T, "Connected to {0}.", effectiveServer)
                : T("Not connected to an exchange server.");
            return AppCommandResponse.Done(message, data);
        }

        private static string FormatUtc(DateTime utc)
            => utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        private static string StateToken(bool moduleOn, ExchangeAccountEntry entry, RemoteStreamState? streamState)
        {
            if (!moduleOn) return "module-off";
            if (entry.IsGuest) return "guest";
            if (entry.NeedsSignIn) return ExchangeAccountEntry.SignInToken(entry.SignIn);
            if (!entry.CommandCapable) return "needs-sign-in";
            if (!streamState.HasValue) return "disconnected";
            switch (streamState.Value)
            {
                case RemoteStreamState.Online: return "online";
                case RemoteStreamState.Connecting: return "connecting";
                case RemoteStreamState.Yielded: return "yielded";
                case RemoteStreamState.ServerWithout: return "server-without";
                case RemoteStreamState.NeedsSignIn: return "needs-sign-in";
                case RemoteStreamState.Retrying: return "retrying";
                default: return "disconnected";
            }
        }
    }
}
