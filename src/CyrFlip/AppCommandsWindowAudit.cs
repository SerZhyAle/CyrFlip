using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text;
using System.Threading;

namespace CyrFlip
{
    /// <summary>A window's controls read for an audit, or why they could not be read.</summary>
    internal sealed class LayoutReadResult
    {
        private LayoutReadResult(WindowReadStatus status, LayoutSnapshot? snapshot)
        {
            Status = status;
            Snapshot = snapshot;
        }

        public WindowReadStatus Status { get; }
        public LayoutSnapshot? Snapshot { get; }

        public static LayoutReadResult Ok(LayoutSnapshot snapshot) => new LayoutReadResult(WindowReadStatus.Ok, snapshot);
        public static LayoutReadResult Fail(WindowReadStatus status) => new LayoutReadResult(status, null);
    }

    /// <summary>A window's picture and where its corner lies on the screen; <see cref="Source"/> says how it was taken.</summary>
    internal sealed class AuditPicture
    {
        public const string FromWindow = "window";
        public const string FromScreen = "screen";

        public AuditPicture(PixelImage image, Point origin, string source)
        {
            Image = image;
            Origin = origin;
            Source = source;
        }

        public PixelImage Image { get; }
        public Point Origin { get; }
        public string Source { get; }
    }

    /// <summary>
    /// What <c>window audit-layout</c> needs from the desktop (ticket CYRFLP-0231): the window selection of
    /// <c>window read</c>, the control tree with fonts, the window's picture, text measuring and a writer for
    /// <c>--out</c>. The production host is <c>CyrFlipContext.WindowAuditHost</c>; the tests supply a scripted one.
    /// </summary>
    internal interface IWindowAuditCommandHost : IWindowInspectCommandHost
    {
        ScreenshotSaver Saver { get; }
        LayoutReadResult ReadLayout(IntPtr window, CancellationToken token);
        /// <summary>The window's own drawing; else the screen when the window is in front; else null.</summary>
        AuditPicture? WindowPicture(IntPtr window);
        /// <summary>The size of a text in a font: one line, or wrapped into <paramref name="width"/> pixels when positive.</summary>
        Size Measure(string text, AuditFont font, int width);
    }

    /// <summary>
    /// <c>window audit-layout</c> (ticket CYRFLP-0231): the faults a person sees at a glance in one window - cut
    /// captions, overlaps, unnamed controls, on request keyboard order and contrast - with an optional marked picture.
    /// A looking verb: it reads the window as <c>window read</c> does and changes nothing.
    /// </summary>
    internal static class AppCommandsWindowAudit
    {
        public const string Verb = "window audit-layout";
        private const int EnvelopeOverheadBytes = 1024;
        private const int MaxMarks = 100;

        public static AppCommandResponse Run(AppCommandInvocation invocation, string workingDir,
            IWindowAuditCommandHost host, Func<string, string> T, CancellationToken token)
        {
            try
            {
                if (!TryParseList(invocation.Option("checks"), LayoutAuditNames.Checks, allowAll: true, out List<string> checks))
                    return Usage(T("The option --checks takes clipped, overlap, names, keyboard, contrast or all."));
                if (checks.Count == 0) checks.AddRange(LayoutAuditNames.DefaultChecks);
                if (!TryParseList(invocation.Option("skip"), LayoutAuditNames.Rules, allowAll: false, out List<string> skip))
                    return Usage(Localization.Format(T, "The option --skip takes rule names: {0}.",
                        string.Join(", ", LayoutAuditNames.Rules)));

                OutputPlan? plan = null;
                string? outArg = invocation.Option("out");
                if (outArg != null)
                {
                    plan = AppCommandsPicture.CheckOut(invocation, outArg, workingDir, host.Saver, T, out AppCommandResponse? bad);
                    if (plan == null) return bad!;
                }

                if (!AppCommandsWindowInspect.TrySelectForReading(invocation, host, T, token,
                        out DesktopWindowInfo target, out AppCommandResponse? refusal))
                    return refusal!;

                LayoutReadResult read = host.ReadLayout(target.Handle, token);
                AppCommandResponse? unread = AppCommandsWindowInspect.ReadRefusal(read.Status, T);
                if (unread != null) return unread;
                LayoutSnapshot snapshot = read.Snapshot!;

                bool needsPicture = plan != null || checks.Contains(LayoutAuditNames.Clipped)
                    || checks.Contains(LayoutAuditNames.Contrast);
                AuditPicture? picture = needsPicture ? host.WindowPicture(target.Handle) : null;

                LayoutAuditResult audit = LayoutAuditRules.Run(snapshot, checks, skip, host.Measure,
                    picture?.Image, picture?.Origin ?? Point.Empty);
                if (token.IsCancellationRequested)
                    return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                        T("CyrFlip did not answer in time. It may still be working."));

                string? written = null;
                if (plan != null)
                {
                    if (picture == null)
                        return AppCommandResponse.Failed(AppCommandReasons.CaptureRefused, AppCommandExit.Failed,
                            T("The window could not be captured."));
                    PixelImage marked = Mark(picture, audit.Findings, snapshot.Scale);
                    AppCommandResponse? failed = AppCommandsPicture.Write(marked, plan, host.Saver, T, out string path);
                    if (failed != null) return failed;
                    written = path;
                }

                return Answer(target, snapshot, checks, skip, audit, picture, written, T);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                AppCommandsLog.Log(Verb, "internal", 0,
                    AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, ex.GetType().Name));
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        private static AppCommandResponse Usage(string message)
            => AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage, message);

        /// <summary>A comma list of known names in the known order; empty when the option is absent.</summary>
        private static bool TryParseList(string? raw, string[] known, bool allowAll, out List<string> values)
        {
            values = new List<string>();
            if (raw == null) return true;
            var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in raw.Split(','))
            {
                string name = part.Trim();
                if (name.Length == 0) continue;
                if (allowAll && string.Equals(name, "all", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string every in known) asked.Add(every);
                    continue;
                }
                if (!known.Contains(name, StringComparer.OrdinalIgnoreCase)) return false;
                asked.Add(name);
            }
            if (asked.Count == 0) return false;
            values.AddRange(known.Where(asked.Contains));
            return true;
        }

        private static AppCommandResponse Answer(DesktopWindowInfo target, LayoutSnapshot snapshot, List<string> checks,
            List<string> skip, LayoutAuditResult audit, AuditPicture? picture, string? written, Func<string, string> T)
        {
            var json = new System.Web.Script.Serialization.JavaScriptSerializer();
            string title = AppCommandsWindowInspect.ClipTitle(target.Title);
            int used = EnvelopeOverheadBytes + Encoding.UTF8.GetByteCount(title) + Encoding.UTF8.GetByteCount(target.Program);

            var listed = new List<object>();
            bool truncated = false;
            for (int i = 0; i < audit.Findings.Count; i++)
            {
                Dictionary<string, object> entry = Map(i + 1, audit.Findings[i]);
                int bytes = Encoding.UTF8.GetByteCount(json.Serialize(entry)) + 1;
                if (listed.Count > 0 && used + bytes > AppCommandsWindowInspect.MaxResponseBytes)
                {
                    truncated = true;
                    break;
                }
                listed.Add(entry);
                used += bytes;
            }

            var byCheck = new Dictionary<string, object>();
            foreach (string check in checks) byCheck[check] = audit.Findings.Count(f => f.Check == check);

            var data = new Dictionary<string, object>
            {
                ["title"] = title,
                ["program"] = target.Program,
                ["pid"] = unchecked((int)target.Pid),
                ["checks"] = checks.ToArray(),
                ["pass"] = audit.Findings.Count == 0 && audit.NotChecked.Count == 0,
                ["count"] = listed.Count,
                ["total"] = audit.Findings.Count,
                ["truncated"] = truncated || snapshot.Truncated,
                ["byCheck"] = byCheck,
                ["controls"] = snapshot.Elements.Count,
                ["shortened"] = audit.Shortened,
                ["rightToLeft"] = snapshot.RightToLeft,
                ["findings"] = listed.ToArray(),
            };
            if (skip.Count > 0) data["skipped"] = skip.ToArray();
            if (audit.NotChecked.Count > 0) data["notChecked"] = audit.NotChecked.ToArray();
            if (picture != null) data["pictureSource"] = picture.Source;
            if (written != null) data["out"] = written;

            string message = audit.Findings.Count == 0
                ? T("No layout faults found in the window.")
                : truncated
                    ? Localization.Format(T, "Found {0} layout faults; listed {1} (the answer limit was reached).",
                        audit.Findings.Count, listed.Count)
                    : Localization.Format(T, "Found {0} layout faults in the window.", audit.Findings.Count);
            return AppCommandResponse.Done(message, data);
        }

        private static Dictionary<string, object> Map(int number, LayoutFinding f)
        {
            var map = new Dictionary<string, object>
            {
                ["n"] = number,
                ["check"] = f.Check,
                ["rule"] = f.Rule,
                ["kind"] = f.Element.Kind,
                // An unnamed control stays unnamed here too, whatever it happens to draw.
                ["name"] = f.Rule == LayoutAuditNames.UnnamedControl ? "" : Named(f.Element),
                ["x"] = f.Area.X,
                ["y"] = f.Area.Y,
                ["width"] = f.Area.Width,
                ["height"] = f.Area.Height,
            };
            if (!string.IsNullOrEmpty(f.Element.AutomationId))
                map["automationId"] = AppCommandsWindowInspect.ClipText(f.Element.AutomationId!,
                    AppCommandsWindowInspect.MaxAutomationIdChars);
            if (f.Other != null)
            {
                map["otherKind"] = f.Other.Kind;
                map["otherName"] = Named(f.Other);
            }
            if (f.NeedPx > 0)
            {
                map["needPx"] = f.NeedPx;
                map["havePx"] = f.HavePx;
            }
            if (f.Required > 0)
            {
                map["ratio"] = f.Ratio;
                map["required"] = f.Required;
            }
            return map;
        }

        /// <summary>The control's name, else the text it draws - a finding should be recognisable.</summary>
        private static string Named(AuditElement e)
            => AppCommandsWindowInspect.ClipText(e.Name.Length > 0 ? e.Name : e.Caption ?? "",
                AppCommandsWindowInspect.MaxNameChars);

        /// <summary>The window's picture with a numbered box around each finding.</summary>
        internal static PixelImage Mark(AuditPicture picture, IReadOnlyList<LayoutFinding> findings, double scale)
        {
            using Bitmap bitmap = picture.Image.ToBitmap();
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                float line = (float)Math.Max(2, Math.Round(2 * scale));
                int textSize = (int)Math.Max(11, Math.Round(11 * scale));
                using var pen = new Pen(Color.FromArgb(230, 208, 0, 0), line);
                using var fill = new SolidBrush(Color.FromArgb(235, 208, 0, 0));
                using var font = new Font("Segoe UI", textSize, FontStyle.Bold, GraphicsUnit.Pixel);
                g.SmoothingMode = SmoothingMode.None;
                for (int i = 0; i < findings.Count && i < MaxMarks; i++)
                {
                    Rectangle box = findings[i].Area;
                    box.Offset(-picture.Origin.X, -picture.Origin.Y);
                    box.Inflate((int)line, (int)line);
                    box.Intersect(new Rectangle(0, 0, bitmap.Width - 1, bitmap.Height - 1));
                    if (box.Width <= 0 || box.Height <= 0) continue;
                    g.DrawRectangle(pen, box);

                    string label = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    SizeF size = g.MeasureString(label, font);
                    float x = Math.Max(0, Math.Min(box.Right - size.Width, bitmap.Width - size.Width));
                    float y = Math.Max(0, box.Top - size.Height);
                    g.FillRectangle(fill, x, y, size.Width, size.Height);
                    g.DrawString(label, font, Brushes.White, x, y);
                }
            }
            return PixelImage.FromBitmap(bitmap);
        }
    }
}
