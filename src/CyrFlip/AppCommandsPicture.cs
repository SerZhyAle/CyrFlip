using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace CyrFlip
{
    /// <summary>
    /// What the picture verbs need from the computer beyond the files they are given (ticket CYRFLP-0228): a writer for
    /// <c>--out</c>, the window list and a window capture for the verbs that may name a window, and Windows' text
    /// recognition. The production host is <c>CyrFlipContext.PictureCommandHost</c>; the tests supply a scripted one.
    /// </summary>
    internal interface IPictureCommandHost
    {
        ScreenshotSaver Saver { get; }
        IReadOnlyList<DesktopWindowInfo> VisibleWindows();
        /// <summary>
        /// The named window's picture - the visible part of the screen, or with <paramref name="covered"/> the window's own
        /// drawing. <paramref name="origin"/> is the picture's top-left corner counted from the window's visible frame.
        /// </summary>
        CaptureStart CaptureWindow(IntPtr window, bool covered, out PixelImage? picture, out Point origin);
        IReadOnlyList<string> OcrLanguages();
        int OcrMaxSide();
        List<OcrLine> Recognize(PixelImage picture, string language, CancellationToken token);
    }

    /// <summary>
    /// The <c>picture</c> verbs (ticket CYRFLP-0228): questions about pictures, so that an agent need not read the picture
    /// itself, and the few operations that make one smaller to read. They run in the caller's own process
    /// (<c>forward: never</c>, APP-COMMANDS 0.7 section 11 names pure image checks): they read the files the caller names,
    /// or look at one window the caller names, and write nothing but the caller's <c>--out</c>. Nothing of a caller's path
    /// and no recognized text goes into a log line.
    /// </summary>
    internal static class AppCommandsPicture
    {
        internal const int MaxSheetPictures = 64;
        internal const int MaxPoints = 64;
        internal const int MaxMatches = 20;
        internal const int MaxWidth = 16000;
        internal const int MaxColumns = 32;
        internal const int MinCellWidth = 16;
        internal const int MaxCellWidth = 4000;
        /// <summary>The cell a sheet gives each picture when nobody says: wide pictures of a window stay readable.</summary>
        internal const int DefaultCellWidth = 600;
        private const int MaxLineChars = 256;

        internal static readonly IReadOnlyList<string> Verbs = new[]
        {
            "picture compare", "picture info", "picture shrink", "picture crop", "picture sheet", "picture find-text",
            "picture annotate",
        };

        public static bool IsPictureVerb(string name)
            => Verbs.Any(verb => string.Equals(verb, name, StringComparison.OrdinalIgnoreCase));

        public static AppCommandResponse Run(AppCommandInvocation invocation, string workingDir, IPictureCommandHost host,
            Func<string, string> T, CancellationToken token)
        {
            try
            {
                switch (invocation.Spec.Name.ToLowerInvariant())
                {
                    case "picture compare": return Compare(invocation, workingDir, host, T);
                    case "picture info": return Info(invocation, workingDir, host, T);
                    case "picture shrink": return Shrink(invocation, workingDir, host, T);
                    case "picture crop": return Crop(invocation, workingDir, host, T);
                    case "picture sheet": return Sheet(invocation, workingDir, host, T);
                    case "picture find-text": return FindText(invocation, workingDir, host, T, token);
                    case "picture annotate": return Annotate(invocation, workingDir, host, T);
                    default:
                        return AppCommandResponse.Refused(AppCommandReasons.UnknownVerb, AppCommandExit.Usage,
                            Localization.Format(T, "Unknown command \"{0}\". Run \"CyrFlip.exe commands\" to see the list.", invocation.Spec.Name));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                    T("CyrFlip did not answer in time. It may still be working."));
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                ScreenshotLog.Log("picture command failed: " + ex.GetType().Name);
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        // ------------------------------------------------------------------ compare

        private static AppCommandResponse Compare(AppCommandInvocation invocation, string workingDir, IPictureCommandHost host,
            Func<string, string> T)
        {
            if (!TryInt(invocation, "tolerance", 0, 0, 255, out int tolerance))
                return Usage(Localization.Format(T, "The option {0} takes a whole number from {1} to {2}.", "--tolerance", 0, 255));

            OutputPlan? plan = null;
            string? outArg = invocation.Option("out");
            if (outArg != null)
            {
                plan = CheckOut(invocation, outArg, workingDir, host.Saver, T, out AppCommandResponse? bad);
                if (plan == null) return bad!;
            }

            PixelImage? a = Load("--a", invocation.Option("a") ?? "", workingDir, T, out AppCommandResponse? refusal);
            if (a == null) return refusal!;
            PixelImage? b = Load("--b", invocation.Option("b") ?? "", workingDir, T, out refusal);
            if (b == null) return refusal!;

            PictureDifference difference = PictureOps.Compare(a, b, tolerance);
            var data = new Dictionary<string, object>
            {
                ["same"] = difference.Same,
                ["differentPercent"] = difference.Percent,
                ["differentPixels"] = difference.DifferentPixels,
                ["sameSize"] = difference.SameSize,
                ["widthA"] = a.Width,
                ["heightA"] = a.Height,
                ["widthB"] = b.Width,
                ["heightB"] = b.Height,
            };
            if (!difference.Same) AddBox(data, difference.Box);

            if (plan != null)
            {
                AppCommandResponse? failed = Write(PictureOps.DifferencePicture(a, b, difference, tolerance), plan, host.Saver, T, out string path);
                if (failed != null) return failed;
                data["path"] = path;
            }

            string message = difference.Same
                ? T("The pictures are the same.")
                : Localization.Format(T, "The pictures differ: {0} percent of the pixels, inside x {1}, y {2}, {3} x {4} pixels.",
                    difference.Percent.ToString("0.###", CultureInfo.InvariantCulture),
                    difference.Box.X, difference.Box.Y, difference.Box.Width, difference.Box.Height);
            return AppCommandResponse.Done(message, data);
        }

        // ------------------------------------------------------------------ info

        private static AppCommandResponse Info(AppCommandInvocation invocation, string workingDir, IPictureCommandHost host,
            Func<string, string> T)
        {
            var points = new List<Point>();
            string? at = invocation.Option("at");
            if (at != null && !TryPoints(at, points))
                return Usage(Localization.Format(T, "--at takes points written as x,y and separated by semicolons, at most {0} of them.", MaxPoints));

            var data = new Dictionary<string, object>();
            PixelImage? picture = Source(invocation, workingDir, host, data, T, out _, out AppCommandResponse? refusal);
            if (picture == null) return refusal!;

            var colours = new List<object>();
            foreach (Point point in points)
            {
                if (point.X < 0 || point.Y < 0 || point.X >= picture.Width || point.Y >= picture.Height)
                    return Usage(Localization.Format(T, "The point {0},{1} is outside the picture, which is {2} x {3} pixels.",
                        point.X, point.Y, picture.Width, picture.Height));
                int argb = picture.At(point.X, point.Y);
                colours.Add(new Dictionary<string, object>
                {
                    ["x"] = point.X,
                    ["y"] = point.Y,
                    ["colour"] = PictureOps.Hex(argb),
                    ["alpha"] = (argb >> 24) & 0xFF,
                });
            }

            PictureFacts facts = PictureOps.Facts(picture);
            data["width"] = picture.Width;
            data["height"] = picture.Height;
            data["blank"] = facts.Blank;
            data["black"] = facts.Black;
            data["mostlyTransparent"] = facts.MostlyTransparent;
            data["transparentPercent"] = facts.TransparentPercent;
            if (facts.Blank) data["colour"] = PictureOps.Hex(facts.Colour);
            if (points.Count > 0) data["points"] = colours.ToArray();

            string message =
                facts.MostlyTransparent ? Localization.Format(T, "The picture is {0} x {1} pixels and mostly transparent.", picture.Width, picture.Height)
                : facts.Black ? Localization.Format(T, "The picture is {0} x {1} pixels and black.", picture.Width, picture.Height)
                : facts.Blank ? Localization.Format(T, "The picture is {0} x {1} pixels of one colour, {2}.", picture.Width, picture.Height, PictureOps.Hex(facts.Colour))
                : Localization.Format(T, "The picture is {0} x {1} pixels.", picture.Width, picture.Height);
            return AppCommandResponse.Done(message, data);
        }

        // ------------------------------------------------------------------ shrink, crop

        private static AppCommandResponse Shrink(AppCommandInvocation invocation, string workingDir, IPictureCommandHost host,
            Func<string, string> T)
        {
            if (!TryInt(invocation, "width", 0, 1, MaxWidth, out int width))
                return Usage(Localization.Format(T, "The option {0} takes a whole number from {1} to {2}.", "--width", 1, MaxWidth));
            OutputPlan? plan = CheckOut(invocation, invocation.Option("out") ?? "", workingDir, host.Saver, T, out AppCommandResponse? refusal);
            if (plan == null) return refusal!;
            PixelImage? source = Load("--in", invocation.Option("in") ?? "", workingDir, T, out refusal);
            if (source == null) return refusal!;

            PixelImage result = PictureOps.Shrink(source, width);
            AppCommandResponse? failed = Write(result, plan, host.Saver, T, out string path);
            if (failed != null) return failed;

            bool resized = !ReferenceEquals(result, source);
            var data = new Dictionary<string, object>
            {
                ["path"] = path,
                ["width"] = result.Width,
                ["height"] = result.Height,
                ["sourceWidth"] = source.Width,
                ["sourceHeight"] = source.Height,
                ["resized"] = resized,
            };
            return AppCommandResponse.Done(resized
                ? Localization.Format(T, "Saved a smaller copy of {0} x {1} pixels.", result.Width, result.Height)
                : Localization.Format(T, "The picture is not wider than {0} pixels, so it was saved at its own size.", width), data);
        }

        private static AppCommandResponse Crop(AppCommandInvocation invocation, string workingDir, IPictureCommandHost host,
            Func<string, string> T)
        {
            if (!TryInt(invocation, "x", 0, 0, MaxWidth, out int x) | !TryInt(invocation, "y", 0, 0, MaxWidth, out int y)
                | !TryInt(invocation, "width", 0, 1, MaxWidth, out int width) | !TryInt(invocation, "height", 0, 1, MaxWidth, out int height))
                return Usage(T("--x and --y take a whole number of pixels from 0, --width and --height from 1."));
            OutputPlan? plan = CheckOut(invocation, invocation.Option("out") ?? "", workingDir, host.Saver, T, out AppCommandResponse? refusal);
            if (plan == null) return refusal!;
            PixelImage? source = Load("--in", invocation.Option("in") ?? "", workingDir, T, out refusal);
            if (source == null) return refusal!;
            if (x + (long)width > source.Width || y + (long)height > source.Height)
                return Usage(Localization.Format(T, "The rectangle does not fit inside the picture, which is {0} x {1} pixels.",
                    source.Width, source.Height));

            PixelImage result = PictureOps.Crop(source, new Rectangle(x, y, width, height));
            AppCommandResponse? failed = Write(result, plan, host.Saver, T, out string path);
            if (failed != null) return failed;
            return AppCommandResponse.Done(Localization.Format(T, "Saved the part, {0} x {1} pixels.", result.Width, result.Height),
                new Dictionary<string, object> { ["path"] = path, ["width"] = result.Width, ["height"] = result.Height });
        }

        // ------------------------------------------------------------------ sheet

        private static AppCommandResponse Sheet(AppCommandInvocation invocation, string workingDir, IPictureCommandHost host,
            Func<string, string> T)
        {
            if (!TryInt(invocation, "columns", 0, 1, MaxColumns, out int columns))
                return Usage(Localization.Format(T, "The option {0} takes a whole number from {1} to {2}.", "--columns", 1, MaxColumns));
            if (!TryInt(invocation, "cell-width", 0, MinCellWidth, MaxCellWidth, out int cellWidth))
                return Usage(Localization.Format(T, "The option {0} takes a whole number from {1} to {2}.", "--cell-width", MinCellWidth, MaxCellWidth));
            OutputPlan? plan = CheckOut(invocation, invocation.Option("out") ?? "", workingDir, host.Saver, T, out AppCommandResponse? refusal);
            if (plan == null) return refusal!;

            var files = new List<string>();
            foreach (string raw in (invocation.Option("in") ?? "").Split(';'))
            {
                string item = raw.Trim();
                if (item.Length == 0) continue;
                if (item.IndexOfAny(new[] { '*', '?' }) >= 0)
                {
                    List<string>? matched = PictureFiles.Expand(item, workingDir, MaxSheetPictures);
                    if (matched == null) return Usage(Localization.Format(T, "{0} is not a path Windows accepts.", "--in"));
                    // A pattern inside the sheet's own folder must not take the previous sheet in.
                    files.AddRange(matched.Where(f => !string.Equals(f, plan.Path, StringComparison.OrdinalIgnoreCase)));
                }
                else
                {
                    if (!PictureFiles.TryFull(item, workingDir, out string full))
                        return Usage(Localization.Format(T, "{0} is not a path Windows accepts.", "--in"));
                    files.Add(full);
                }
                if (files.Count > MaxSheetPictures)
                    return Usage(Localization.Format(T, "A sheet takes at most {0} pictures.", MaxSheetPictures));
            }
            if (files.Count == 0)
                return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                    Localization.Format(T, "There is no picture file where {0} points.", "--in"));

            IReadOnlyList<string> captions = PictureOps.Captions(files);
            var items = new List<SheetItem>();
            var used = 0L;
            if (cellWidth == 0) cellWidth = DefaultCellWidth;
            for (int i = 0; i < files.Count; i++)
            {
                PixelImage? picture = Load("--in", files[i], workingDir, T, out refusal);
                if (picture == null) return refusal!;
                // Kept at the cell's width only: 64 full screens would not fit in memory.
                PixelImage small = PictureOps.Shrink(picture, cellWidth);
                used += (long)small.Width * small.Height;
                if (used > PictureOps.MaxSheetPixels) return TooBig(T);
                items.Add(new SheetItem(captions[i], small));
            }

            // A cell no wider than the widest picture: a sheet of small pictures carries no empty paper.
            cellWidth = Math.Min(cellWidth, Math.Max(MinCellWidth, items.Max(i => i.Picture.Width)));
            if (columns == 0) columns = PictureOps.DefaultColumns(items.Count);
            columns = Math.Min(columns, items.Count);
            PixelImage? sheet = PictureOps.Sheet(items, columns, cellWidth);
            if (sheet == null) return TooBig(T);
            AppCommandResponse? failed = Write(sheet, plan, host.Saver, T, out string path);
            if (failed != null) return failed;

            var data = new Dictionary<string, object>
            {
                ["path"] = path,
                ["width"] = sheet.Width,
                ["height"] = sheet.Height,
                ["pictures"] = items.Count,
                ["columns"] = columns,
                ["rows"] = (items.Count + columns - 1) / columns,
            };
            return AppCommandResponse.Done(
                Localization.Format(T, "Saved a sheet of {0} pictures, {1} x {2} pixels.", items.Count, sheet.Width, sheet.Height), data);
        }

        private static AppCommandResponse TooBig(Func<string, string> T)
            => Usage(T("The sheet would be too large. Give fewer pictures or a smaller --cell-width."));

        // ------------------------------------------------------------------ find-text

        private static AppCommandResponse FindText(AppCommandInvocation invocation, string workingDir, IPictureCommandHost host,
            Func<string, string> T, CancellationToken token)
        {
            string query = invocation.Option("text") ?? "";
            if (PictureText.Fold(query).Length == 0) return Usage(T("Give the text to find with --text."));

            IReadOnlyList<string> installed = host.OcrLanguages();
            if (installed.Count == 0)
                return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                    T("Windows has no language it can recognize text in. Add one in the language settings of Windows."));
            List<string> order;
            string? asked = invocation.Option("language");
            if (asked != null)
            {
                string? picked = PictureText.Pick(installed, asked);
                if (picked == null)
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        Localization.Format(T, "Windows cannot recognize text in \"{0}\". It can in: {1}.",
                            AppCommandsWindowInspect.ClipText(asked, 32), string.Join(", ", installed)));
                order = new List<string> { picked };
            }
            else
            {
                order = PictureText.LanguageOrder(installed, query);
            }

            var data = new Dictionary<string, object>();
            PixelImage? picture = Source(invocation, workingDir, host, data, T, out Point origin, out AppCommandResponse? refusal);
            if (picture == null) return refusal!;

            int maxSide = host.OcrMaxSide();
            double scale = PictureText.ReadingScale(picture.Width, picture.Height, maxSide);
            PixelImage readable = PictureOps.Flatten(picture);
            if (scale != 1.0)
                readable = PictureOps.Scale(readable, Math.Max(1, (int)(picture.Width * scale)), Math.Max(1, (int)(picture.Height * scale)));

            var tried = new List<string>();
            var matches = new List<TextMatch>();
            foreach (string language in order)
            {
                token.ThrowIfCancellationRequested();
                tried.Add(language);
                matches = PictureText.Find(host.Recognize(readable, language, token), query);
                if (matches.Count > 0) break;
            }

            var found = new List<object>();
            foreach (TextMatch match in matches.Take(MaxMatches))
            {
                // Back to the picture's own pixels, and for a window on to the positions "input click" takes.
                var box = Rectangle.FromLTRB((int)Math.Floor(match.Box.Left / scale), (int)Math.Floor(match.Box.Top / scale),
                    (int)Math.Ceiling(match.Box.Right / scale), (int)Math.Ceiling(match.Box.Bottom / scale));
                box.Offset(origin);
                var entry = new Dictionary<string, object>();
                AddBox(entry, box);
                entry["line"] = AppCommandsWindowInspect.ClipText(match.Line, MaxLineChars);
                found.Add(entry);
            }

            data["found"] = matches.Count > 0;
            data["count"] = matches.Count;
            data["matches"] = found.ToArray();
            data["languages"] = tried.ToArray();
            if (matches.Count > 0)
            {
                data["language"] = tried[tried.Count - 1];
                AddBox(data, (Dictionary<string, object>)found[0]);
            }

            string message = matches.Count == 0
                ? T("The text is not on the picture.")
                : Localization.Format(T, "Places where the text was found: {0}.", matches.Count);
            return AppCommandResponse.Done(message, data);
        }

        // ------------------------------------------------------------------ annotate

        private static AppCommandResponse Annotate(AppCommandInvocation invocation, string workingDir, IPictureCommandHost host,
            Func<string, string> T)
        {
            bool hasWidth = invocation.HasOption("width");
            bool hasPublishWidth = invocation.HasOption("publish-width");
            if (hasWidth && hasPublishWidth)
                return Usage(T("Give either --width or --publish-width, not both."));
            if (!TryInt(invocation, "width", 0, 1, MaxWidth, out int targetWidth))
                return Usage(Localization.Format(T, "The option {0} takes a whole number from {1} to {2}.", "--width", 1, MaxWidth));
            if (!TryInt(invocation, "publish-width", 0, 1, MaxWidth, out int publishWidth))
                return Usage(Localization.Format(T, "The option {0} takes a whole number from {1} to {2}.", "--publish-width", 1, MaxWidth));
            bool hasRadius = invocation.HasOption("radius");
            if (!TryInt(invocation, "radius", 0, PictureAnnotator.MinRadius, PictureAnnotator.MaxRadius, out int radiusOverride))
                return Usage(Localization.Format(T, "The option {0} takes a whole number from {1} to {2}.",
                    "--radius", PictureAnnotator.MinRadius, PictureAnnotator.MaxRadius));

            Color defaultFill = AnnotationPalette.DefaultCalloutFill;
            string? colorArg = invocation.Option("color");
            if (colorArg != null && !AnnotationPalette.TryParseHexColor(colorArg, out defaultFill))
                return Usage(T("The option --color takes a hex colour like #D32F2F or #EBD32F2F."));

            OutputPlan? plan = CheckOut(invocation, invocation.Option("out") ?? "", workingDir, host.Saver, T, out AppCommandResponse? refusal);
            if (plan == null) return refusal!;

            string? markersJson = ReadMarkersJson(invocation, workingDir, T, out refusal);
            if (markersJson == null) return refusal!;

            if (!PictureAnnotator.TryParseMarkers(markersJson, out List<CalloutMarkerSpec> specs, out CalloutParseProblem problem))
                return Usage(MarkerParseMessage(problem, T));

            PixelImage? source = Load("--in", invocation.Option("in") ?? "", workingDir, T, out refusal);
            if (source == null) return refusal!;

            if (!PictureAnnotator.FitsInPicture(specs, source.Width, source.Height))
                return Usage(Localization.Format(T, "A marker lies outside the picture, which is {0} x {1} pixels.",
                    source.Width, source.Height));

            PixelImage annotated = PictureAnnotator.Annotate(source, specs,
                hasWidth ? targetWidth : (int?)null,
                hasPublishWidth ? publishWidth : (int?)null,
                hasRadius ? radiusOverride : (int?)null,
                defaultFill,
                out IReadOnlyList<PlacedCalloutMarker> placed,
                out bool resized);

            AppCommandResponse? failed = Write(annotated, plan, host.Saver, T, out string path);
            if (failed != null) return failed;

            var markerData = new object[placed.Count];
            for (int i = 0; i < placed.Count; i++)
            {
                PlacedCalloutMarker m = placed[i];
                markerData[i] = new Dictionary<string, object>
                {
                    ["number"] = m.Number,
                    ["x"] = m.X,
                    ["y"] = m.Y,
                    ["radius"] = m.Radius,
                };
            }

            var data = new Dictionary<string, object>
            {
                ["path"] = path,
                ["width"] = annotated.Width,
                ["height"] = annotated.Height,
                ["sourceWidth"] = source.Width,
                ["sourceHeight"] = source.Height,
                ["resized"] = resized,
                ["count"] = placed.Count,
                ["markers"] = markerData,
            };
            return AppCommandResponse.Done(
                Localization.Format(T, "Saved the annotated picture ({0} markers), {1} x {2} pixels.",
                    placed.Count, annotated.Width, annotated.Height), data);
        }

        private static string? ReadMarkersJson(AppCommandInvocation invocation, string workingDir, Func<string, string> T,
            out AppCommandResponse? refusal)
        {
            refusal = null;
            string? inline = invocation.Option("markers");
            if (inline != null) return inline;

            string fileArg = invocation.Option("markers-file") ?? "";
            if (!PictureFiles.TryFull(fileArg, workingDir, out string full))
            {
                refusal = Usage(Localization.Format(T, "{0} is not a path Windows accepts.", "--markers-file"));
                return null;
            }
            try
            {
                if (!File.Exists(full))
                {
                    refusal = AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("There is no markers file where --markers-file points."));
                    return null;
                }
                if (new FileInfo(full).Length > PictureAnnotator.MaxMarkersFileBytes)
                {
                    refusal = Usage(Localization.Format(T, "The markers file is too large: at most {0} bytes.",
                        PictureAnnotator.MaxMarkersFileBytes));
                    return null;
                }
                return File.ReadAllText(full, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                refusal = AppCommandResponse.Failed(AppCommandReasons.IoError, AppCommandExit.IoError,
                    Localization.Format(T, "The file {0} names could not be read.", "--markers-file"));
                return null;
            }
        }

        private static string MarkerParseMessage(CalloutParseProblem problem, Func<string, string> T)
        {
            switch (problem)
            {
                case CalloutParseProblem.Empty:
                    return T("The marker list is empty.");
                case CalloutParseProblem.TooMany:
                    return Localization.Format(T, "At most {0} markers can be drawn on one picture.", PictureAnnotator.MaxMarkers);
                case CalloutParseProblem.BadNumber:
                    return Localization.Format(T, "Every marker needs a whole number from {0} to {1} in number.",
                        PictureAnnotator.MinNumber, PictureAnnotator.MaxNumber);
                case CalloutParseProblem.BadPosition:
                    return T("Every marker needs either x and y or a positive box (x, y, width, height).");
                case CalloutParseProblem.BadColor:
                    return T("A marker colour must be written as #RRGGBB or #AARRGGBB.");
                case CalloutParseProblem.BadRadius:
                    return Localization.Format(T, "A marker radius must be a whole number from {0} to {1}.",
                        PictureAnnotator.MinRadius, PictureAnnotator.MaxRadius);
                case CalloutParseProblem.BadAnchor:
                    return T("A box marker anchor must be top-left, top-right, center, bottom-left or bottom-right.");
                default:
                    return T("Give a JSON array of marker objects in --markers or --markers-file.");
            }
        }

        // ------------------------------------------------------------------ the picture: a file or a window

        /// <summary>The picture of <c>--in</c>, or of the one window the window options name; never both.</summary>
        private static PixelImage? Source(AppCommandInvocation invocation, string workingDir, IPictureCommandHost host,
            Dictionary<string, object> data, Func<string, string> T, out Point origin, out AppCommandResponse? refusal)
        {
            origin = Point.Empty;
            string? file = invocation.Option("in");
            bool window = invocation.Option("window-pid") != null || invocation.Option("window-title") != null
                          || invocation.Option("program") != null;
            if (file != null && window)
            {
                refusal = Usage(T("Give either --in or a window, not both."));
                return null;
            }
            if (file == null && !window)
            {
                refusal = Usage(T("Give a picture with --in, or name a window with --window-pid, --window-title or --program."));
                return null;
            }
            bool covered = invocation.Flag("covered");
            if (file != null)
            {
                if (covered)
                {
                    refusal = Usage(T("--covered applies only when a window is named."));
                    return null;
                }
                return Load("--in", file, workingDir, T, out refusal);
            }

            if (!AppCommandsWindowInspect.TryParseFilters(invocation, requireAtLeastOne: true, T,
                    out uint? pid, out string? title, out string? program, out refusal))
                return null;
            var matched = host.VisibleWindows().Where(w => AppCommandsWindowInspect.Matches(w, pid, title, program)).ToList();
            if (matched.Count == 0)
            {
                refusal = AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                    T("No open window matches. Check the pid, program name, or give a longer part of the window's title."));
                return null;
            }
            if (matched.Count > 1)
            {
                refusal = Usage(T("More than one open window matches. Combine --window-pid, --program, or a longer part of --window-title so only one window is meant."));
                return null;
            }

            DesktopWindowInfo target = matched[0];
            PixelImage? captured = null;
            CaptureStart start = target.Minimized
                ? CaptureStart.WindowHidden
                : host.CaptureWindow(target.Handle, covered, out captured, out origin);
            if (start != CaptureStart.Started || captured == null)
            {
                refusal = CaptureRefusal(start, T);
                return null;
            }
            data["title"] = AppCommandsWindowInspect.ClipTitle(target.Title);
            data["program"] = target.Program;
            data["pid"] = unchecked((int)target.Pid);
            return captured;
        }

        private static AppCommandResponse CaptureRefusal(CaptureStart start, Func<string, string> T)
        {
            switch (start)
            {
                case CaptureStart.WindowHidden:
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("The named window is minimized or outside the screens, so there is nothing on the screen to capture. Restore it, then run the command again."));
                case CaptureStart.WindowElevated:
                    return AppCommandResponse.Refused(AppCommandReasons.Elevation, AppCommandExit.Permission,
                        T("The named window runs as administrator, so CyrFlip cannot capture it behind other windows. Run CyrFlip as administrator, or capture it uncovered without --covered."));
                case CaptureStart.CoveredRefused:
                    return AppCommandResponse.Failed(AppCommandReasons.CaptureRefused, AppCommandExit.Failed,
                        T("The named window does not allow direct capture behind other windows, so no image was saved. Bring it to the front and capture it without --covered."));
                default:
                    return AppCommandResponse.Failed(AppCommandReasons.CaptureFailed, AppCommandExit.Failed,
                        T("The window could not be captured."));
            }
        }

        private static PixelImage? Load(string option, string argument, string workingDir, Func<string, string> T,
            out AppCommandResponse? refusal)
        {
            refusal = null;
            if (!PictureFiles.TryFull(argument, workingDir, out string full))
            {
                refusal = Usage(Localization.Format(T, "{0} is not a path Windows accepts.", option));
                return null;
            }
            try
            {
                if (!File.Exists(full))
                {
                    refusal = AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        Localization.Format(T, "There is no picture file where {0} points.", option));
                    return null;
                }
                PixelImage? picture = PictureFiles.Load(full, out PictureLoadProblem problem);
                if (picture != null) return picture;
                refusal = Usage(problem == PictureLoadProblem.TooLarge
                    ? Localization.Format(T, "The picture {0} names is too large: at most {1} megapixels.", option, PictureFiles.MaxMegapixels)
                    : Localization.Format(T, "The file {0} names is not a picture CyrFlip can read.", option));
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                refusal = AppCommandResponse.Failed(AppCommandReasons.IoError, AppCommandExit.IoError,
                    Localization.Format(T, "The file {0} names could not be read.", option));
                return null;
            }
        }

        // ------------------------------------------------------------------ the output

        internal static OutputPlan? CheckOut(AppCommandInvocation invocation, string target, string workingDir,
            ScreenshotSaver saver, Func<string, string> T, out AppCommandResponse? refusal)
        {
            refusal = null;
            OutputResolution resolution = OutputPlan.ResolveFile(target, workingDir, invocation.Flag("overwrite"), saver.FileSystem);
            if (resolution.Plan != null
                && resolution.Plan.Path.EndsWith(ScreenshotSaver.Extension, StringComparison.OrdinalIgnoreCase))
                return resolution.Plan;
            if (resolution.Plan != null || resolution.Problem == OutputProblem.NotAFile)
                refusal = Usage(T("--out must be a file name ending in .png."));
            else
                refusal = new AppCommandResponse
                {
                    Status = resolution.Status,
                    ExitCode = resolution.ExitCode,
                    Reason = resolution.Reason,
                    Message = AppCommandsScreenshots.MessageOf(resolution.Problem, T),
                };
            return null;
        }

        internal static AppCommandResponse? Write(PixelImage picture, OutputPlan plan, ScreenshotSaver saver,
            Func<string, string> T, out string path)
        {
            path = "";
            byte[] png;
            using (Bitmap bitmap = picture.ToBitmap()) png = ClipboardImage.EncodePng(bitmap);
            ScreenshotSaver.SaveToResult saved = saver.SaveTo(png, DateTime.Now, plan);
            switch (saved.Outcome)
            {
                case ScreenshotSaver.SaveToOutcome.Saved:
                    path = saved.FilePath ?? plan.Path;
                    return null;
                case ScreenshotSaver.SaveToOutcome.Exists:
                    return AppCommandResponse.Failed(AppCommandReasons.Exists, AppCommandExit.NotReady,
                        AppCommandsScreenshots.MessageOf(OutputProblem.Exists, T));
                case ScreenshotSaver.SaveToOutcome.DiskFull:
                    return AppCommandResponse.Failed(AppCommandReasons.NoSpace, AppCommandExit.NoSpace,
                        T("The disk is full. The picture was not saved."));
                case ScreenshotSaver.SaveToOutcome.FolderMissing:
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        AppCommandsScreenshots.MessageOf(OutputProblem.MissingFolder, T));
                default:
                    ScreenshotLog.Log("picture save failed: " + saved.Reason);
                    return AppCommandResponse.Failed(AppCommandReasons.IoError, AppCommandExit.IoError,
                        T("The file could not be written. The picture was not saved."));
            }
        }

        // ------------------------------------------------------------------ small things

        private static AppCommandResponse Usage(string message)
            => AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage, message);

        /// <summary>A given option as a whole number in range; <paramref name="absent"/> when it was not given.</summary>
        private static bool TryInt(AppCommandInvocation invocation, string name, int absent, int min, int max, out int value)
        {
            value = absent;
            string? raw = invocation.Option(name);
            if (raw == null) return true;
            return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
        }

        private static bool TryPoints(string raw, List<Point> points)
        {
            foreach (string pair in raw.Split(';'))
            {
                if (pair.Trim().Length == 0) continue;
                string[] parts = pair.Split(',');
                if (parts.Length != 2
                    || !int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
                    || !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)
                    || points.Count >= MaxPoints)
                    return false;
                points.Add(new Point(x, y));
            }
            return points.Count > 0;
        }

        private static void AddBox(Dictionary<string, object> data, Rectangle box)
        {
            data["x"] = box.X;
            data["y"] = box.Y;
            data["width"] = box.Width;
            data["height"] = box.Height;
        }

        private static void AddBox(Dictionary<string, object> data, Dictionary<string, object> entry)
        {
            foreach (string key in new[] { "x", "y", "width", "height" }) data[key] = entry[key];
        }
    }
}
