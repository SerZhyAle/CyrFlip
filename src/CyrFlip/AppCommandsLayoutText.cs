using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Web.Script.Serialization;

namespace CyrFlip
{
    /// <summary>
    /// File-system seam for the batch file form of <c>text convert</c> and <c>text flip-case</c> (ticket CYRFLP-0265):
    /// builds on <see cref="IScreenshotFileSystem"/> so <see cref="OutputPlan.ResolveFile"/> and atomic temp+rename writes
    /// are shared verbatim, adding only bounded input reads. Production uses <see cref="DiskTextBatchFileSystem"/>; tests
    /// supply an in-memory fake.
    /// </summary>
    internal interface ITextBatchFileSystem : IScreenshotFileSystem
    {
        long FileLength(string path);
        byte[] ReadAllBytes(string path);
    }

    /// <summary>Live disk implementation of <see cref="ITextBatchFileSystem"/> over <see cref="ScreenshotSaver"/>'s own atomic writer.</summary>
    internal sealed class DiskTextBatchFileSystem : ITextBatchFileSystem
    {
        public static readonly DiskTextBatchFileSystem Instance = new DiskTextBatchFileSystem();
        private readonly IScreenshotFileSystem _inner = new ScreenshotSaver().FileSystem;

        public bool DirectoryExists(string path) => _inner.DirectoryExists(path);
        public void CreateDirectory(string path) => _inner.CreateDirectory(path);
        public bool FileExists(string path) => _inner.FileExists(path);
        public void WriteAllBytes(string path, byte[] bytes) => _inner.WriteAllBytes(path, bytes);
        public bool MoveNoReplace(string from, string to) => _inner.MoveNoReplace(from, to);
        public bool MoveReplace(string from, string to) => _inner.MoveReplace(from, to);
        public void DeleteFile(string path) => _inner.DeleteFile(path);
        public long FileLength(string path) => new FileInfo(path).Length;
        public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);
    }

    /// <summary>
    /// The seam between the layout verbs and Windows (ticket S0109): which layouts are installed, which one the window
    /// the person last typed in has, CapsLock, and the request itself. The production host is
    /// <see cref="IndicatorLayoutHost"/>; a test supplies a fake, so the whole answer table is a unit test with no
    /// keyboard, no window and no registry.
    /// </summary>
    internal interface ILayoutCommandHost
    {
        /// <summary>The installed layouts in Windows' own order.</summary>
        IReadOnlyList<LayoutEntry> Entries();
        /// <summary>The layout of the window the person last typed in; null with no usable window (none tracked, or one of ours).</summary>
        LayoutEntry? Active();
        bool CapsLockOn();
        /// <summary>Ask that window for the layout; posts nothing when it already has it.</summary>
        SwitchOutcome Switch(IntPtr hkl);
        /// <summary>Run once after a request was posted, so the marker follows at once, as it does after the tray click.</summary>
        void AfterSwitch();
    }

    /// <summary>
    /// The five verbs of the layout and text group (ticket S0109, APP-COMMANDS 0.2): <c>layout list</c>,
    /// <c>layout current</c>, <c>layout switch</c>, <c>text convert</c> and <c>text flip-case</c>. Each is a pure
    /// function over the parsed invocation and what it is handed, so the running copy and a one-shot process answer
    /// alike. Order inside each: the arguments (exit 10) -> the layout a value names (10 or 11) -> the act -> the answer.
    /// Nothing the caller typed - a text, a path - goes into a message or a log line, except a layout value, which is
    /// cut to <see cref="ValueChars"/> characters.
    /// </summary>
    internal static class AppCommandsLayoutText
    {
        /// <summary>The verb's own bound on <c>--text</c>; the parser's 32 KiB as UTF-8 always stops a text first.</summary>
        public const int MaxTextChars = 32768;
        /// <summary>Maximum byte size of a batch <c>--in</c> file (ticket CYRFLP-0265).</summary>
        public const int MaxBatchInputBytes = 10 * 1024 * 1024;
        /// <summary>Maximum number of items accepted in one batch <c>--in</c> file (ticket CYRFLP-0265).</summary>
        public const int MaxBatchItems = 50000;
        /// <summary>The longest layout value a message repeats.</summary>
        public const int ValueChars = 16;
        /// <summary>
        /// How long one answer line may be. The caller reads at most <see cref="AppCommandLine.MaxRequestBytes"/> bytes of
        /// it, and a text of 32 KiB can come back longer than it went (Latin letters become two-byte Cyrillic ones), so a
        /// result that would not fit is refused instead of being cut or arriving unreadable.
        /// </summary>
        public const int MaxAnswerBytes = AppCommandLine.MaxRequestBytes - 256;

        /// <summary>The conversion as the product runs it: Windows' own mappings, the built-in table for the seeded pair.</summary>
        public static string ProductConverter(string text, string fromKlid, string toKlid, bool convertSymbols)
            => KeyboardLayoutConverter.Convert(text, fromKlid, toKlid, convertSymbols);

        /// <summary>Builds a reusable single-resolution converter for a batch call (ticket CYRFLP-0265).</summary>
        public static Func<string, string> ProductConverterFactory(string fromKlid, string toKlid, bool convertSymbols)
            => KeyboardLayoutConverter.CreateConverter(fromKlid, toKlid, convertSymbols);

        // ------------------------------------------------------------------ layout list

        /// <summary>
        /// The installed layouts, one object each with <c>klid</c>, <c>code</c> and <c>label</c>. <paramref name="running"/> is
        /// whether a running copy answers: only then does every object carry <c>current</c>, true for exactly the layout of
        /// <paramref name="active"/> (false everywhere with no usable window).
        /// </summary>
        public static AppCommandResponse LayoutList(IReadOnlyList<LayoutEntry> entries, LayoutEntry? active, bool running,
            Func<string, string> T)
        {
            try
            {
                if (entries.Count == 0)
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("Windows reports no keyboard layouts to list."));
                var layouts = new List<object>();
                foreach (LayoutEntry entry in entries)
                {
                    var item = new Dictionary<string, object>
                    {
                        ["klid"] = entry.Klid, ["code"] = entry.Code, ["label"] = entry.Label,
                    };
                    if (running) item["current"] = active != null && active.Hkl == entry.Hkl;
                    layouts.Add(item);
                }
                var data = new Dictionary<string, object> { ["count"] = entries.Count, ["layouts"] = layouts.ToArray() };
                string[] members = running ? new[] { "code", "klid", "label", "current" } : new[] { "code", "klid", "label" };
                return AppCommandResponse.Done(AppCommandsInspection.ListMessage(
                    Localization.Format(T, "Layouts listed: {0}.", entries.Count), data, ("layouts", members)), data);
            }
            catch (Exception ex)
            {
                return Crashed("layout list", ex, T);
            }
        }

        // ------------------------------------------------------------------ layout current

        public static AppCommandResponse LayoutCurrent(LayoutEntry? active, bool capsLock, Func<string, string> T)
        {
            try
            {
                if (active == null) return NoWindow(T);
                return AppCommandResponse.Done(Localization.Format(T, "The layout is {0} ({1}).", active.Code, active.Klid),
                    new Dictionary<string, object> { ["code"] = active.Code, ["klid"] = active.Klid, ["capsLock"] = capsLock });
            }
            catch (Exception ex)
            {
                return Crashed("layout current", ex, T);
            }
        }

        // ------------------------------------------------------------------ layout switch

        public static AppCommandResponse LayoutSwitch(AppCommandInvocation invocation, ILayoutCommandHost host, Func<string, string> T)
        {
            try
            {
                string raw = invocation.Option("to") ?? "";
                LayoutValue value = LayoutValue.Parse(raw);
                if (value.Kind == LayoutValueKind.Invalid)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("The value of --to names no keyboard layout. Give a language code such as en, a KLID such as 00000409, or next."));

                var catalog = new LayoutCatalog(host.Entries());
                LayoutEntry? target = null;
                if (value.Kind != LayoutValueKind.Next)
                {
                    target = catalog.Find(value);
                    if (target == null)
                    {
                        // Named but absent is 11, a value no layout could carry is 10 (Assumed 3). Never added to Windows.
                        if (!catalog.NamesSomething(value))
                            return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                                T("The value of --to names no keyboard layout. Give a language code such as en, a KLID such as 00000409, or next."));
                        return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                            Localization.Format(T, "The keyboard layout \"{0}\" is not installed in Windows. CyrFlip does not add layouts.", Show(raw)));
                    }
                }
                else if (catalog.Entries.Count < 2)
                {
                    // Nothing failed and no screen to say it on: answered, not switched (Assumed 6).
                    if (catalog.Entries.Count == 0)
                        return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, T("Windows reports no keyboard layouts to list."));
                    return Answer(catalog.Entries[0], switched: false,
                        T("Nothing to switch to: Windows has only one keyboard layout installed."));
                }

                LayoutEntry? active = host.Active();
                if (active == null) return NoWindow(T);
                if (target == null)
                {
                    // The tray click's rotation: the same arithmetic over the same list.
                    IntPtr[] installed = catalog.Entries.Select(e => e.Hkl).ToArray();
                    IntPtr next = LayoutSwitcher.NextAfter(installed, active.Hkl);
                    target = catalog.Entries.First(e => e.Hkl == next);
                }

                if (target.Hkl == active.Hkl)
                    return Answer(target, switched: false,
                        Localization.Format(T, "The layout {0} ({1}) is already active.", target.Code, target.Klid));

                switch (host.Switch(target.Hkl))
                {
                    case SwitchOutcome.Requested:
                        host.AfterSwitch();
                        return Answer(target, switched: true,
                            Localization.Format(T, "Asked the window to switch to {0} ({1}).", target.Code, target.Klid));
                    case SwitchOutcome.AlreadyActive:
                        return Answer(target, switched: false,
                            Localization.Format(T, "The layout {0} ({1}) is already active.", target.Code, target.Klid));
                    default:
                        return NoWindow(T);
                }
            }
            catch (Exception ex)
            {
                return Crashed("layout switch", ex, T);
            }
        }

        private static AppCommandResponse Answer(LayoutEntry layout, bool switched, string message)
            => AppCommandResponse.Done(message, new Dictionary<string, object>
            {
                ["klid"] = layout.Klid, ["code"] = layout.Code, ["switched"] = switched,
            });

        private static AppCommandResponse NoWindow(Func<string, string> T)
            => AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                T("There is no window to act on. Click in the program you type in, then try again."));

        // ------------------------------------------------------------------ text convert

        /// <summary>
        /// A text typed in one layout, read as the same keys of another. <paramref name="installed"/> is the PC's layouts;
        /// <paramref name="convert"/> is the converter (<see cref="ProductConverter"/>, or a test's with a fixed layout list).
        /// A code no installed layout carries falls back to the curated primary KLID of that language - which is what lets
        /// the seeded US and Russian pair reach the built-in table without the Russian keyboard - and any other layout that
        /// is not installed has no table, so it is refused naming the value. <c>--symbols</c> is true when absent and the
        /// stored setting is never read.
        /// </summary>
        public static AppCommandResponse TextConvert(AppCommandInvocation invocation, IReadOnlyList<LayoutEntry> installed,
            Func<string, string, string, bool, string> convert, Func<string, string> T)
            => TextConvert(invocation, installed, "", (from, to, symbols) => text => convert(text, from, to, symbols),
                DiskTextBatchFileSystem.Instance, T);

        public static AppCommandResponse TextConvert(AppCommandInvocation invocation, IReadOnlyList<LayoutEntry> installed,
            string workingDir, Func<string, string, string, bool, string> convert, ITextBatchFileSystem fs,
            Func<string, string> T)
            => TextConvert(invocation, installed, workingDir, (from, to, symbols) => text => convert(text, from, to, symbols),
                fs, T);

        public static AppCommandResponse TextConvert(AppCommandInvocation invocation, IReadOnlyList<LayoutEntry> installed,
            string workingDir, Func<string, string, bool, Func<string, string>> createConverter,
            ITextBatchFileSystem fs, Func<string, string> T)
        {
            try
            {
                bool hasIn = invocation.HasOption("in");
                bool hasText = invocation.HasOption("text");
                if (hasIn && hasText)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "Give exactly one of {0}.", "--text, --in"));

                if (!hasIn)
                {
                    AppCommandResponse? badSingle = RejectBatchOnlyOptions(invocation, T);
                    if (badSingle != null) return badSingle;
                    badSingle = CheckText(invocation, T, out string text);
                    if (badSingle != null) return badSingle;

                    AppCommandResponse? badLayouts = ResolveConvertPair(invocation, installed, T, out string fromKlid, out string toKlid, out bool symbols);
                    if (badLayouts != null) return badLayouts;

                    string converted = createConverter(fromKlid, toKlid, symbols)(text);
                    return Fitted(converted, !string.Equals(converted, text, StringComparison.Ordinal),
                        T("Converted the text."), T);
                }

                AppCommandResponse? badPair = ResolveConvertPair(invocation, installed, T, out string batchFrom, out string batchTo, out bool batchSymbols);
                if (badPair != null) return badPair;

                return RunBatch(invocation, workingDir, fs, () => createConverter(batchFrom, batchTo, batchSymbols),
                    count => Localization.Format(T, "Converted {0} texts.", count), T);
            }
            catch (Exception ex)
            {
                return Crashed("text convert", ex, T);
            }
        }

        private static AppCommandResponse? ResolveConvertPair(AppCommandInvocation invocation, IReadOnlyList<LayoutEntry> installed,
            Func<string, string> T, out string fromKlid, out string toKlid, out bool symbols)
        {
            fromKlid = "";
            toKlid = "";
            symbols = invocation.Option("symbols") == null || invocation.Flag("symbols");

            var catalog = new LayoutCatalog(installed);
            string? resolvedFrom = Side(invocation, "from", catalog, T, out bool fromInstalled, out AppCommandResponse? bad);
            if (resolvedFrom == null) return bad!;
            string? resolvedTo = Side(invocation, "to", catalog, T, out bool toInstalled, out bad);
            if (resolvedTo == null) return bad!;

            if (string.Equals(resolvedFrom, resolvedTo, StringComparison.OrdinalIgnoreCase))
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("The two layouts are the same. Name two different layouts."));
            if (!(fromInstalled && toInstalled) && !KeyboardLayoutConverter.IsBuiltInPair(resolvedFrom, resolvedTo))
                return NotInstalledHere(invocation.Option(fromInstalled ? "to" : "from") ?? "", T);

            fromKlid = resolvedFrom;
            toKlid = resolvedTo;
            return null;
        }

        /// <summary>
        /// The KLID one side names, whether that layout is installed, or null with the refusal in <paramref name="refusal"/>.
        /// Internal because the selection verbs share the layout-value grammar byte for byte (ticket S0129).
        /// </summary>
        internal static string? Side(AppCommandInvocation invocation, string option, LayoutCatalog catalog, Func<string, string> T,
            out bool installed, out AppCommandResponse? refusal)
        {
            installed = false;
            refusal = null;
            string raw = invocation.Option(option) ?? "";
            LayoutValue value = LayoutValue.Parse(raw);
            AppCommandResponse NamesNothing() => AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                Localization.Format(T, "The value of --{0} names no keyboard layout. Give a language code such as en, or a KLID such as 00000409.", option));

            // "next" is a rotation of a switch; here it names nothing.
            if (value.Kind != LayoutValueKind.Klid && value.Kind != LayoutValueKind.Code)
            {
                refusal = NamesNothing();
                return null;
            }

            LayoutEntry? entry = catalog.Find(value);
            if (entry != null)
            {
                installed = true;
                return entry.Klid;
            }
            // Not installed. A code of a curated language still has a KLID, which is what lets the seeded US and Russian
            // pair reach the built-in table without the Russian keyboard; the pair check in the caller decides.
            if (value.Kind == LayoutValueKind.Code)
            {
                string? curated = LayoutCatalog.CuratedPrimaryKlid(value.Text);
                if (curated != null) return curated;
            }
            if (!catalog.NamesSomething(value))
            {
                refusal = NamesNothing();
                return null;
            }
            // A KLID Windows can name but this PC has not: the caller refuses it unless it is the built-in pair.
            if (value.Kind == LayoutValueKind.Klid) return value.Text;
            refusal = NotInstalledHere(raw, T);
            return null;
        }

        private static AppCommandResponse NotInstalledHere(string raw, Func<string, string> T)
            => AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                Localization.Format(T, "The keyboard layout \"{0}\" is not installed on this PC, so the text cannot be converted from or to it.", Show(raw)));

        // ------------------------------------------------------------------ text flip-case

        public static AppCommandResponse TextFlipCase(AppCommandInvocation invocation, Func<string, string> T)
            => TextFlipCase(invocation, "", DiskTextBatchFileSystem.Instance, T);

        public static AppCommandResponse TextFlipCase(AppCommandInvocation invocation, string workingDir,
            ITextBatchFileSystem fs, Func<string, string> T)
        {
            try
            {
                bool hasIn = invocation.HasOption("in");
                bool hasText = invocation.HasOption("text");
                if (hasIn && hasText)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "Give exactly one of {0}.", "--text, --in"));

                if (!hasIn)
                {
                    AppCommandResponse? badSingle = RejectBatchOnlyOptions(invocation, T);
                    if (badSingle != null) return badSingle;
                    badSingle = CheckText(invocation, T, out string text);
                    if (badSingle != null) return badSingle;
                    string flipped = CaseFlipEngine.Flip(text);
                    return Fitted(flipped, !string.Equals(flipped, text, StringComparison.Ordinal), T("Flipped the case of the text."), T);
                }

                return RunBatch(invocation, workingDir, fs, () => CaseFlipEngine.Flip,
                    count => Localization.Format(T, "Flipped the case of {0} texts.", count), T);
            }
            catch (Exception ex)
            {
                return Crashed("text flip-case", ex, T);
            }
        }

        // ------------------------------------------------------------------ batch file form (CYRFLP-0265)

        private static AppCommandResponse? RejectBatchOnlyOptions(AppCommandInvocation invocation, Func<string, string> T)
        {
            if (invocation.HasOption("out") || invocation.HasOption("format") || invocation.HasOption("overwrite"))
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("The options --out, --format and --overwrite apply only with --in."));
            return null;
        }

        private static AppCommandResponse RunBatch(AppCommandInvocation invocation, string workingDir, ITextBatchFileSystem fs,
            Func<Func<string, string>> createTransform, Func<int, string> doneMessage, Func<string, string> T)
        {
            string? outArg = invocation.Option("out");
            if (string.IsNullOrEmpty(outArg))
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("Give --out with --in."));

            string inArg = invocation.Option("in") ?? "";
            if (!TryResolveInputPath(inArg, workingDir, out string inFull))
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "{0} is not a path Windows accepts.", "--in"));

            bool overwrite = invocation.Flag("overwrite");
            OutputResolution outResolution = OutputPlan.ResolveFile(outArg!, workingDir, overwrite, fs);
            if (outResolution.Plan == null)
                return ResolveOutFailure(outResolution.Problem, T);
            OutputPlan plan = outResolution.Plan;

            string format = ResolveBatchFormat(invocation.Option("format"), inFull);

            if (fs.DirectoryExists(inFull) || !fs.FileExists(inFull))
                return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                    T("The file in --in does not exist."));

            byte[] raw;
            try
            {
                long length = fs.FileLength(inFull);
                if (length > MaxBatchInputBytes)
                    return AppCommandResponse.Refused(AppCommandReasons.TooLarge, AppCommandExit.Usage,
                        Localization.Format(T, "The file in --in is too large. The limit is {0} bytes.", MaxBatchInputBytes));
                raw = fs.ReadAllBytes(inFull);
                if (raw.Length > MaxBatchInputBytes)
                    return AppCommandResponse.Refused(AppCommandReasons.TooLarge, AppCommandExit.Usage,
                        Localization.Format(T, "The file in --in is too large. The limit is {0} bytes.", MaxBatchInputBytes));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return AppCommandResponse.Failed(AppCommandReasons.IoError, AppCommandExit.IoError,
                    Localization.Format(T, "The file {0} names could not be read.", "--in"));
            }

            string content;
            try
            {
                content = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(raw);
            }
            catch (DecoderFallbackException)
            {
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("The file in --in is not valid UTF-8 text."));
            }
            if (content.Length > 0 && content[0] == '\uFEFF') content = content.Substring(1);

            AppCommandResponse? parseError = ParseBatchItems(content, format, T, out List<string> items);
            if (parseError != null) return parseError;

            Func<string, string> transform = createTransform();
            var results = new string[items.Count];
            int changedCount = 0;
            for (int i = 0; i < items.Count; i++)
            {
                string source = items[i];
                string converted = transform(source);
                results[i] = converted;
                if (!string.Equals(converted, source, StringComparison.Ordinal)) changedCount++;
            }

            byte[] outBytes = SerializeBatch(results, format);
            AppCommandResponse? writeError = WriteBatchOutput(outBytes, plan, fs, T);
            if (writeError != null) return writeError;

            return AppCommandResponse.Done(doneMessage(results.Length), new Dictionary<string, object>
            {
                ["path"] = plan.Path,
                ["format"] = format,
                ["count"] = results.Length,
                ["changedCount"] = changedCount,
                ["changed"] = changedCount > 0,
            });
        }

        internal static string ResolveBatchFormat(string? formatOption, string inputPath)
        {
            if (!string.IsNullOrEmpty(formatOption))
                return string.Equals(formatOption, "json", StringComparison.OrdinalIgnoreCase) ? "json" : "lines";
            return inputPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "json" : "lines";
        }

        private static AppCommandResponse? ParseBatchItems(string content, string format, Func<string, string> T,
            out List<string> items)
        {
            items = new List<string>();
            if (format == "json")
            {
                object? parsed;
                try
                {
                    var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 8 };
                    parsed = serializer.DeserializeObject(content);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("The file in --in must hold a JSON array of strings."));
                }
                if (!(parsed is object[] array))
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("The file in --in must hold a JSON array of strings."));
                if (array.Length == 0)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("The input file has no texts to convert."));
                if (array.Length > MaxBatchItems)
                    return AppCommandResponse.Refused(AppCommandReasons.TooLarge, AppCommandExit.Usage,
                        Localization.Format(T, "Too many texts in --in. The limit is {0}.", MaxBatchItems));
                items = new List<string>(array.Length);
                foreach (object? element in array)
                {
                    if (!(element is string s))
                        return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                            T("The file in --in must hold a JSON array of strings."));
                    if (s.Length > MaxTextChars)
                        return AppCommandResponse.Refused(AppCommandReasons.TooLarge, AppCommandExit.Usage,
                            Localization.Format(T, "The text is too long. The limit is {0} characters.", MaxTextChars));
                    items.Add(s);
                }
                return null;
            }

            if (content.Length == 0)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("The input file has no texts to convert."));

            using var reader = new StringReader(content);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (items.Count >= MaxBatchItems)
                    return AppCommandResponse.Refused(AppCommandReasons.TooLarge, AppCommandExit.Usage,
                        Localization.Format(T, "Too many texts in --in. The limit is {0}.", MaxBatchItems));
                if (line.Length > MaxTextChars)
                    return AppCommandResponse.Refused(AppCommandReasons.TooLarge, AppCommandExit.Usage,
                        Localization.Format(T, "The text is too long. The limit is {0} characters.", MaxTextChars));
                items.Add(line);
            }
            if (items.Count == 0)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("The input file has no texts to convert."));
            return null;
        }

        private static byte[] SerializeBatch(string[] results, string format)
        {
            string text;
            if (format == "json")
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                text = serializer.Serialize(results);
            }
            else
            {
                var sb = new StringBuilder();
                for (int i = 0; i < results.Length; i++)
                    sb.Append(results[i]).Append('\n');
                text = sb.ToString();
            }
            return new UTF8Encoding(false).GetBytes(text);
        }

        private static AppCommandResponse? WriteBatchOutput(byte[] bytes, OutputPlan plan, ITextBatchFileSystem fs,
            Func<string, string> T)
        {
            string full = plan.Path;
            string folder = Path.GetDirectoryName(full) ?? ".";
            string temp = Path.Combine(folder, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            bool moved = false;
            try
            {
                fs.WriteAllBytes(temp, bytes);
                if (plan.Overwrite) fs.MoveReplace(temp, full);
                else if (fs.FileExists(full) || !fs.MoveNoReplace(temp, full))
                    return AppCommandResponse.Failed(AppCommandReasons.Exists, AppCommandExit.NotReady,
                        T("A file with this name already exists. Choose another name, or add --overwrite to replace it."));
                moved = true;
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (ex is DirectoryNotFoundException)
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("The folder in --out does not exist. CyrFlip does not create it."));
                if (ex is IOException io)
                {
                    int win32 = io.HResult & 0xFFFF;
                    if (win32 == 39 || win32 == 112)
                        return AppCommandResponse.Failed(AppCommandReasons.NoSpace, AppCommandExit.NoSpace,
                            T("The disk is full. Nothing was written."));
                    if (win32 == 3)
                        return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                            T("The folder in --out does not exist. CyrFlip does not create it."));
                }
                return AppCommandResponse.Failed(AppCommandReasons.IoError, AppCommandExit.IoError,
                    T("The file in --out could not be written."));
            }
            finally
            {
                if (!moved)
                {
                    try { fs.DeleteFile(temp); } catch (Exception) { }
                }
            }
        }

        private static AppCommandResponse ResolveOutFailure(OutputProblem problem, Func<string, string> T)
        {
            switch (problem)
            {
                case OutputProblem.MissingFolder:
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("The folder in --out does not exist. CyrFlip does not create it."));
                case OutputProblem.Exists:
                    return AppCommandResponse.Failed(AppCommandReasons.Exists, AppCommandExit.NotReady,
                        T("A file with this name already exists. Choose another name, or add --overwrite to replace it."));
                case OutputProblem.NotAFile:
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("--out must be the file to write: any name Windows accepts, with or without an extension - not a folder and not a path ending in a backslash."));
                default:
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("--out is not a path Windows accepts here: no device names, no control characters, none of < > \" | * ?, no name ending in a space or a dot (or with a space before its extension), a colon only after the drive letter."));
            }
        }

        private static readonly char[] ForbiddenInputChars = { '<', '>', '"', '|', '*', '?' };

        private static bool TryResolveInputPath(string raw, string workingDir, out string full)
        {
            full = "";
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > OutputPlan.MaxPathChars) return false;
            string norm = raw.Replace('/', '\\');
            if (norm.StartsWith(@"\\?\", StringComparison.Ordinal) || norm.StartsWith(@"\\.\", StringComparison.Ordinal))
                return false;
            if (norm.EndsWith("\\", StringComparison.Ordinal)) return false;
            for (int i = 0; i < norm.Length; i++)
            {
                char c = norm[i];
                if (c < ' ' || Array.IndexOf(ForbiddenInputChars, c) >= 0) return false;
                if (c == ':' && (i != 1 || !IsAsciiLetter(norm[0]) || norm.Length < 3 || norm[2] != '\\')) return false;
            }
            try
            {
                string combined = norm;
                if (!IsFullyQualifiedPath(norm))
                {
                    string dir = (workingDir ?? "").Replace('/', '\\');
                    if (!IsFullyQualifiedPath(dir)) return false;
                    combined = norm.StartsWith("\\", StringComparison.Ordinal)
                        ? Path.Combine(Path.GetPathRoot(dir) ?? "", norm.TrimStart('\\'))
                        : Path.Combine(dir, norm);
                }
                full = Path.GetFullPath(combined);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException
                                       || ex is PathTooLongException || ex is SecurityException)
            {
                return false;
            }
            if (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal))
                return false;
            return Path.GetFileName(full).Length > 0;
        }

        private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        private static bool IsFullyQualifiedPath(string path)
            => (path.Length >= 3 && IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
               || path.StartsWith(@"\\", StringComparison.Ordinal);

        // ------------------------------------------------------------------ shared

        /// <summary>The refusal of an empty or over-long <c>--text</c> (10), else null with the text.</summary>
        private static AppCommandResponse? CheckText(AppCommandInvocation invocation, Func<string, string> T, out string text)
        {
            text = invocation.Option("text") ?? "";
            if (text.Length == 0)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("The command needs some text. Give it with --text."));
            if (text.Length > MaxTextChars)
                return AppCommandResponse.Refused(AppCommandReasons.TooLarge, AppCommandExit.Usage,
                    Localization.Format(T, "The text is too long. The limit is {0} characters.", MaxTextChars));
            return null;
        }

        /// <summary>The answer of a text verb, or - when the text would not fit in one answer line - the refusal that says so.</summary>
        private static AppCommandResponse Fitted(string text, bool changed, string message, Func<string, string> T)
        {
            AppCommandResponse response = AppCommandResponse.Done(message,
                new Dictionary<string, object> { ["text"] = text, ["changed"] = changed });
            if (Encoding.UTF8.GetByteCount(AppCommandProtocol.Serialize(response)) > MaxAnswerBytes)
                return AppCommandResponse.Refused(AppCommandReasons.TooLarge, AppCommandExit.Usage,
                    T("The converted text is too long to answer in one piece. Use a shorter text."));
            return response;
        }

        /// <summary>A layout value as a message repeats it: short, one line.</summary>
        private static string Show(string value)
        {
            var shown = new StringBuilder();
            foreach (char c in value.Length <= ValueChars ? value : value.Substring(0, ValueChars))
                shown.Append(char.IsControl(c) ? ' ' : c);
            if (value.Length > ValueChars) shown.Append("..");
            return shown.ToString();
        }

        /// <summary>A fault would otherwise fault the task: the caller always gets an answer. Only the type is logged.</summary>
        private static AppCommandResponse Crashed(string verb, Exception ex, Func<string, string> T)
        {
            LauncherLog.Log("Command: " + verb + " failed: " + ex.GetType().Name);
            return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                T("The command failed. The log bundle on the About page has the details."));
        }
    }

    /// <summary>
    /// The production side of <see cref="ILayoutCommandHost"/>: a thin object over the indicator that owns "the window
    /// the person last typed in". It holds no state of its own. The window is asked for at the moment of each call; none
    /// of it is activated (a command leaves windows as it found them, unlike the tray click, which has taken the focus).
    /// </summary>
    internal sealed class IndicatorLayoutHost : ILayoutCommandHost
    {
        private readonly CursorIndicator _indicator;

        public IndicatorLayoutHost(CursorIndicator indicator)
        {
            _indicator = indicator;
        }

        public IReadOnlyList<LayoutEntry> Entries() => InstalledEntries();

        public LayoutEntry? Active()
        {
            IntPtr window = _indicator.CommandTargetWindow();
            if (window == IntPtr.Zero) return null;
            IntPtr hkl = CursorIndicator.HklOf(window);
            string klid = LayoutIdentity.KlidForHkl(hkl).ToUpperInvariant();
            return new LayoutEntry(hkl, klid, LayoutIdentity.CodeFor(unchecked((uint)(long)hkl), klid), "");
        }

        public bool CapsLockOn() => CursorIndicator.IsCapsLockOn();

        public SwitchOutcome Switch(IntPtr hkl) => LayoutSwitcher.SwitchToHkl(_indicator.CommandTargetWindow(), hkl);

        public void AfterSwitch() => _indicator.Poll();

        /// <summary>
        /// The layouts of <c>GetKeyboardLayoutList</c> in Windows' order - the running copy and a one-shot process ask
        /// the same call, so they list the same layouts in the same order. The label (Windows' own name, read from the
        /// registry and a resource file) is looked up only when somebody reads it, so a switch pays nothing for it on the
        /// hooks' thread.
        /// </summary>
        internal static IReadOnlyList<LayoutEntry> InstalledEntries()
        {
            var entries = new List<LayoutEntry>();
            foreach (IntPtr hkl in KeyboardLayoutConverter.InstalledLayouts())
            {
                string klid = LayoutIdentity.KlidForHkl(hkl).ToUpperInvariant();
                if (klid.Length == 0) continue;
                entries.Add(new LayoutEntry(hkl, klid, LayoutIdentity.CodeFor(unchecked((uint)(long)hkl), klid),
                    () => InputLayouts.DisplayNameFor(klid)));
            }
            return entries;
        }
    }
}
