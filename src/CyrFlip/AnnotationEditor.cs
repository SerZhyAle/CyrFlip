using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// The draw-on-capture editor (ticket S0071, section 6; extended in CYRFLP-0198): the frozen
    /// capture held on screen while the user draws annotations on it, before anything reaches the
    /// clipboard or the disk. Area mode shows the chosen region at full brightness and dims everything
    /// outside it; full mode shows everything at full brightness. OK composes the shapes onto a copy
    /// of the frame (<see cref="AnnotationComposer"/>) and hands it to the caller - Cancel hands over
    /// nothing and disposes the frame. Every exit path disposes the frame exactly once.
    ///
    /// <para><b>Retained native Win32 exception (Q157-4, CYRFLP-0178):</b> the per-monitor drawing canvas stays on
    /// native Win32/WinForms in <c>net10.0-windows</c> (listed in <c>ModernUiBoundary.RetainedWin32Exceptions</c>)
    /// for 1:1 physical-pixel frame painting and GDI+ composition, while its floating <see cref="ScreenshotToolbar"/>
    /// is one of the retained hand-drawn windows.</para>
    /// </summary>
    internal sealed class AnnotationEditor : IDisposable
    {
        private readonly Bitmap _frame;             // owned here; disposed on every exit path
        private readonly Rectangle _virtual;
        private readonly Rectangle? _region;        // null = full mode
        private readonly IntPtr _returnTo;
        private readonly List<MonitorWindow> _windows = new List<MonitorWindow>();
        private readonly AnnotationHistory _history = new AnnotationHistory();
        private readonly Dictionary<AnnotationShape, (Bitmap Patch, Rectangle Rect)> _redactionCache
            = new Dictionary<AnnotationShape, (Bitmap Patch, Rectangle Rect)>();
        private readonly ScreenshotToolbar _toolbar;
        private readonly Func<string, string> _translate;
        private readonly int _monitorDpi;
        private readonly int _redactionBlockSize;
        private int _nextIndex;
        private AnnotationTool _tool = AnnotationTool.Rectangle;
        private RedactionMode _redactionMode = RedactionMode.Pixelate;
        private AnnotationStrokePreset _strokePreset = AnnotationStrokePreset.Medium;
        private Color _ink = AnnotationPalette.Default;
        private int _strokeWidth;
        private bool _dragging;
        private bool _erasing;
        private Point _anchor;
        private Rectangle _previewBounds;
        private readonly List<Point> _freehandPoints = new List<Point>();
        private readonly List<AnnotationShape> _erasedThisDrag = new List<AnnotationShape>();
        private TextBox? _textInput;
        private Font? _textFont;
        private MonitorWindow? _textWindow;
        private Point _textOrigin;
        private bool _finished;
        private bool _frameDisposed;

        /// <summary>Raised once, on OK, with the composed image; the caller owns it from here.</summary>
        public event Action<Bitmap>? Delivered;
        /// <summary>Raised once, on every other exit (Esc, the toolbar's Cancel, focus lost, display changed).</summary>
        public event Action? Cancelled;

        /// <summary>
        /// The default outline width of the editor (Q6): 3 physical px scaled by the DPI of the
        /// monitor under the pointer at editor open - the frame is one bitmap, so one scale for all.
        /// </summary>
        public static int StrokeWidthFor(Point pointerPhysical)
            => StrokeWidthFor(pointerPhysical, AnnotationStrokePreset.Medium);

        public static int StrokeWidthFor(Point pointerPhysical, AnnotationStrokePreset preset)
            => Math.Max(1, (int)Math.Round(
                AnnotationShape.PresetBaseWidth(preset)
                * MarkerSize.MonitorDpi(MarkerSize.MonitorAt(pointerPhysical.X, pointerPhysical.Y))
                / 96.0));

        public AnnotationEditor(Bitmap frame, Rectangle virtualScreen, Rectangle? region,
            IEnumerable<Rectangle> monitors, IntPtr returnTo, Func<string, string> translate)
        {
            _frame = frame;
            _virtual = virtualScreen;
            _region = region;
            _returnTo = returnTo;
            _translate = translate;
            Point pointer = ScreenCapture.CursorPosition();
            _monitorDpi = MarkerSize.MonitorDpi(MarkerSize.MonitorAt(pointer.X, pointer.Y));
            _strokeWidth = Math.Max(1, (int)Math.Round(AnnotationShape.PresetBaseWidth(_strokePreset) * _monitorDpi / 96.0));
            _redactionBlockSize = AnnotationRedactor.BlockSizeForDpi(_monitorDpi);

            foreach (Rectangle monitor in monitors)
                _windows.Add(new MonitorWindow(this, monitor));

            _toolbar = new ScreenshotToolbar(_tool, _ink, translate);
            _toolbar.ToolChanged += tool =>
            {
                if (tool != AnnotationTool.Text) CommitTextInput();
                _tool = tool;
                UpdateCursors();
                FocusCanvas();
            };
            _toolbar.RedactionModeChanged += mode =>
            {
                _redactionMode = mode;
                FocusCanvas();
            };
            _toolbar.StrokePresetChanged += preset =>
            {
                _strokePreset = preset;
                _strokeWidth = Math.Max(1, (int)Math.Round(AnnotationShape.PresetBaseWidth(preset) * _monitorDpi / 96.0));
                UpdateActiveTextBoxStyle();
                if (!HasActiveTextInput) FocusCanvas();
                else _textInput?.Focus();
            };
            _toolbar.ColorChanged += ink =>
            {
                _ink = ink;
                RepaintAll();
                if (!HasActiveTextInput) FocusCanvas();
                else _textInput?.Focus();
            };
            _toolbar.UndoRequested += () => { Undo(); if (!HasActiveTextInput) FocusCanvas(); };
            _toolbar.RedoRequested += () => { Redo(); if (!HasActiveTextInput) FocusCanvas(); };
            _toolbar.CancelRequested += Cancel;
            _toolbar.ClearRequested += () => { ClearAll(); FocusCanvas(); };
            _toolbar.OkRequested += Ok;
            _toolbar.HelpAction += () => { if (_windows.Count > 0) ContextHelp.Open(_windows.FirstOrDefault(w => w.Monitor.Contains(ScreenCapture.CursorPosition())) ?? _windows[0]); };
            SyncHistoryButtons();
        }

        /// <summary>Shapes committed so far, in commit order - the audit-facing view the tests read.</summary>
        public IReadOnlyList<AnnotationShape> Shapes => _history.Shapes;

        /// <summary>The window the editor returns the foreground to on every exit.</summary>
        public IntPtr ReturnTo => _returnTo;

        private bool HasActiveTextInput => _textInput != null;

        /// <summary>Show every window, take the foreground under the pointer, and put the toolbar beside it.</summary>
        public void Show()
        {
            foreach (MonitorWindow window in _windows) window.Show();
            Point pointer = ScreenCapture.CursorPosition();
            MonitorWindow active = WindowAt(pointer);
            ForegroundActivator.Activate(active);
            active.Focus();
            // The toolbar is shown near the current pointer and clamped into the pointer's monitor;
            // its Show would steal the foreground, and the editor has to keep it (Esc/Enter), so the
            // editor window under the pointer takes it straight back.
            _toolbar.Show();
            _toolbar.PlaceNear(pointer);
            ForegroundActivator.Activate(active);
            active.Focus();
            // Activating a topmost window raises it above the other topmost windows - the toolbar
            // included - and the window covers its whole monitor, so without this the toolbar sits
            // under it, shown and unreachable.
            RaiseToolbar();
        }

        private MonitorWindow WindowAt(Point physical) => _windows.Find(w => w.Monitor.Contains(physical)) ?? _windows[0];

        /// <summary>
        /// The toolbar back on top of every editor window, without activating it. Called after Show and
        /// after each activation of a monitor window (a click on the picture): Windows raises the
        /// activated window, and the toolbar - a topmost window of the same band - is not owned by it.
        /// </summary>
        private void RaiseToolbar()
        {
            if (_finished || !_toolbar.IsHandleCreated) return;
            WindowInterop.SetWindowPos(_toolbar.Handle, WindowInterop.HWND_TOPMOST, 0, 0, 0, 0,
                WindowInterop.SWP_NOMOVE | WindowInterop.SWP_NOSIZE | WindowInterop.SWP_NOACTIVATE);
        }

        /// <summary>
        /// A click on the toolbar makes it the foreground window, and Esc / Enter / Ctrl+Z / Ctrl+Y belong
        /// to the monitor windows - the keys went dead until the next click on the picture. After a pick the
        /// foreground goes back to the editor window beside the toolbar.
        /// </summary>
        private void FocusCanvas()
        {
            if (_finished || _windows.Count == 0 || !_toolbar.IsHandleCreated) return;
            Rectangle bounds = _toolbar.Bounds;
            MonitorWindow canvas = WindowAt(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
            ForegroundActivator.Activate(canvas);
            canvas.Focus();
        }

        private void UpdateCursors()
        {
            Cursor cursor = _tool == AnnotationTool.Text ? Cursors.IBeam : Cursors.Cross;
            foreach (MonitorWindow window in _windows)
                window.Cursor = cursor;
        }

        private void SyncHistoryButtons()
            => _toolbar.SetHistoryState(_history.CanUndo, _history.CanRedo);

        private void RepaintAll()
        {
            foreach (MonitorWindow window in _windows)
                window.InvalidateVirtual(_virtual);
        }

        // ---- Text Callouts ---------------------------------------------------------------------

        private void BeginTextInput(MonitorWindow window, Point pointer)
        {
            CancelTextInput();
            _textWindow = window;
            _textOrigin = pointer;

            ThemePalette palette = _toolbar.CurrentPalette;
            var font = new Font("Segoe UI", AnnotationShape.TextFontSizeFor(_strokeWidth), FontStyle.Bold, GraphicsUnit.Pixel);
            int localX = Math.Max(4, Math.Min(pointer.X - window.Monitor.X, Math.Max(4, window.Monitor.Width - 150)));
            int localY = Math.Max(4, Math.Min(pointer.Y - window.Monitor.Y, Math.Max(4, window.Monitor.Height - 40)));
            int initWidth = Math.Min(160, Math.Max(60, window.Monitor.Width - localX - 8));

            var box = new TextBox
            {
                BorderStyle = BorderStyle.FixedSingle,
                Font = font,
                BackColor = palette.SurfaceRaised,
                ForeColor = palette.TextPrimary,
                Location = new Point(localX, localY),
                Width = initWidth,
                AcceptsReturn = false,
                Multiline = false,
            };
            box.TextChanged += (_, _) => ResizeTextInput();
            _textFont = font;
            _textInput = box;
            window.Controls.Add(box);
            box.Show();
            box.Focus();
            RaiseToolbar();
        }

        private void ResizeTextInput()
        {
            if (_textInput == null || _textWindow == null) return;
            Size measured = TextRenderer.MeasureText(
                _textInput.Text.Length > 0 ? _textInput.Text : "W",
                _textInput.Font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            int minW = 140;
            int maxW = Math.Max(minW, _textWindow.Monitor.Width - _textInput.Left - 8);
            int desired = Math.Max(minW, Math.Min(maxW, measured.Width + 20));
            if (_textInput.Width != desired)
                _textInput.Width = desired;
        }

        private void UpdateActiveTextBoxStyle()
        {
            if (_textInput == null) return;
            Font? oldFont = _textFont;
            var nextFont = new Font("Segoe UI", AnnotationShape.TextFontSizeFor(_strokeWidth), FontStyle.Bold, GraphicsUnit.Pixel);
            _textFont = nextFont;
            _textInput.Font = nextFont;
            oldFont?.Dispose();
            ResizeTextInput();
        }

        private void CommitTextInput()
        {
            if (_textInput == null) return;
            string raw = _textInput.Text;
            Point origin = _textOrigin;
            DisposeTextInputControl();

            string trimmed = raw.Trim();
            if (trimmed.Length == 0) return;

            AnnotationShape shape = AnnotationShape.CreateText(origin, trimmed, _ink, _strokeWidth, _nextIndex++);
            _history.Commit(shape);
            SyncHistoryButtons();
            Rectangle bounds = shape.Bounds;
            bounds.Inflate(6, 6);
            foreach (MonitorWindow window in _windows)
                window.InvalidateVirtual(bounds);
        }

        private void CancelTextInput()
            => DisposeTextInputControl();

        private void DisposeTextInputControl()
        {
            if (_textInput != null)
            {
                Control? parent = _textInput.Parent;
                parent?.Controls.Remove(_textInput);
                _textInput.Dispose();
                _textInput = null;
            }
            if (_textFont != null)
            {
                _textFont.Dispose();
                _textFont = null;
            }
            _textWindow = null;
        }

        // ---- Drawing ---------------------------------------------------------------------------

        private void BeginDrag(MonitorWindow window, Point pointer)
        {
            if (HasActiveTextInput)
            {
                CommitTextInput();
                if (_tool == AnnotationTool.Text)
                {
                    BeginTextInput(window, pointer);
                    return;
                }
            }

            if (_tool == AnnotationTool.Text)
            {
                BeginTextInput(window, pointer);
                return;
            }

            if (_tool == AnnotationTool.StepBadge)
            {
                AnnotationShape badge = AnnotationShape.CreateStepBadge(
                    pointer, _history.NextStepNumber, _ink, _strokeWidth, _nextIndex++);
                _history.Commit(badge);
                SyncHistoryButtons();
                Rectangle bounds = badge.Bounds;
                bounds.Inflate(4, 4);
                foreach (MonitorWindow w in _windows)
                    w.InvalidateVirtual(bounds);
                return;
            }

            if (_tool == AnnotationTool.Eraser)
            {
                _erasing = true;
                _erasedThisDrag.Clear();
                EraseAt(pointer);
                return;
            }

            _dragging = true;
            _anchor = pointer;
            _freehandPoints.Clear();
            if (_tool == AnnotationTool.Freehand || _tool == AnnotationTool.Highlighter)
                _freehandPoints.Add(pointer);
            _previewBounds = PreviewBounds(pointer);
            foreach (MonitorWindow w in _windows)
                w.InvalidateVirtual(_previewBounds);
        }

        private void TrackDrag(Point pointer)
        {
            if (_erasing)
            {
                EraseAt(pointer);
                return;
            }
            if (!_dragging) return;

            if (_tool == AnnotationTool.Freehand || _tool == AnnotationTool.Highlighter)
            {
                Point last = _freehandPoints[_freehandPoints.Count - 1];
                if (Math.Abs(pointer.X - last.X) >= 2 || Math.Abs(pointer.Y - last.Y) >= 2)
                    _freehandPoints.Add(pointer);
            }

            // Repaint the preview's old and new area, never the whole screen: a mouse move must not
            // invalidate a multi-monitor frame.
            Rectangle next = PreviewBounds(pointer);
            Rectangle repaint = Rectangle.Union(_previewBounds, next);
            _previewBounds = next;
            foreach (MonitorWindow window in _windows)
                window.InvalidateVirtual(repaint);
        }

        private Rectangle PreviewBounds(Point pointer)
        {
            if ((_tool == AnnotationTool.Freehand || _tool == AnnotationTool.Highlighter) && _freehandPoints.Count > 0)
            {
                int minX = pointer.X;
                int maxX = pointer.X;
                int minY = pointer.Y;
                int maxY = pointer.Y;
                foreach (Point pt in _freehandPoints)
                {
                    if (pt.X < minX) minX = pt.X;
                    if (pt.X > maxX) maxX = pt.X;
                    if (pt.Y < minY) minY = pt.Y;
                    if (pt.Y > maxY) maxY = pt.Y;
                }
                int pad = (_tool == AnnotationTool.Highlighter
                    ? AnnotationShape.HighlighterWidthFor(_strokeWidth)
                    : _strokeWidth) + 4;
                var freeBounds = new Rectangle(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
                freeBounds.Inflate(pad, pad);
                return freeBounds;
            }

            Rectangle bounds = ScreenCapture.Normalize(_anchor, pointer);
            bounds.Inflate(_strokeWidth + 4, _strokeWidth + 4);
            return bounds;
        }

        private void EndDrag(Point pointer)
        {
            if (_erasing)
            {
                _erasing = false;
                if (_erasedThisDrag.Count > 0)
                {
                    // One drag is one undoable action, whatever it removed.
                    _history.CommitErase(_erasedThisDrag.ToList());
                    _erasedThisDrag.Clear();
                    PruneRedactionCache();
                    SyncHistoryButtons();
                }
                return;
            }
            if (!_dragging) return;
            _dragging = false;

            if (_tool == AnnotationTool.Freehand || _tool == AnnotationTool.Highlighter)
            {
                if (_freehandPoints.Count == 0 || _freehandPoints[_freehandPoints.Count - 1] != pointer)
                    _freehandPoints.Add(pointer);
                if (AnnotationShape.IsDegeneratePolyline(_freehandPoints))
                {
                    _freehandPoints.Clear();
                    RepaintBounds(PreviewBounds(pointer));
                    return;
                }
                AnnotationKind freeKind = _tool == AnnotationTool.Highlighter
                    ? AnnotationKind.Highlighter
                    : AnnotationKind.Freehand;
                AnnotationShape stroke = AnnotationShape.CreateFreehand(
                    freeKind, _freehandPoints, _ink, _strokeWidth, _nextIndex++);
                _freehandPoints.Clear();
                _history.Commit(stroke);
                SyncHistoryButtons();
                Rectangle dirty = stroke.Bounds;
                dirty.Inflate(AnnotationShape.HighlighterWidthFor(_strokeWidth) + 4,
                    AnnotationShape.HighlighterWidthFor(_strokeWidth) + 4);
                RepaintBounds(dirty);
                return;
            }

            if (AnnotationShape.IsDegenerate(_anchor, pointer))
            {
                RepaintBounds(PreviewBounds(pointer));
                return;   // a click, not a shape
            }

            AnnotationShape shape = _tool == AnnotationTool.Redact
                ? AnnotationShape.CreateRedaction(_redactionMode, _anchor, pointer, _redactionBlockSize, _nextIndex++)
                : new AnnotationShape(KindOf(_tool), _anchor, pointer, _ink, _nextIndex++, _strokeWidth);

            _history.Commit(shape);
            SyncHistoryButtons();
            RepaintBounds(PreviewBounds(pointer));
        }

        private void RepaintBounds(Rectangle area)
        {
            foreach (MonitorWindow window in _windows)
                window.InvalidateVirtual(area);
        }

        private static AnnotationKind KindOf(AnnotationTool tool) => tool switch
        {
            AnnotationTool.Ellipse => AnnotationKind.Ellipse,
            AnnotationTool.FilledEllipse => AnnotationKind.FilledEllipse,
            AnnotationTool.Rectangle => AnnotationKind.Rectangle,
            AnnotationTool.FilledRectangle => AnnotationKind.FilledRectangle,
            AnnotationTool.Line => AnnotationKind.Line,
            AnnotationTool.Arrow => AnnotationKind.Arrow,
            _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, "not a drag-shape tool"),
        };

        /// <summary>
        /// The eraser removes objects, not pixels: every committed shape whose hit test matches the
        /// pointer, topmost first as encountered. It cannot touch the frozen frame.
        /// </summary>
        private void EraseAt(Point pointer)
        {
            int inflate = Math.Max(_strokeWidth, 8);
            for (int i = _history.Shapes.Count - 1; i >= 0; i--)
            {
                AnnotationShape shape = _history.Shapes[i];
                if (_erasedThisDrag.Contains(shape)) continue;
                if (!shape.HitTest(pointer, inflate)) continue;
                _history.RemoveDuringErase(shape);
                _erasedThisDrag.Add(shape);
                Rectangle bounds = shape.Bounds;
                bounds.Inflate(inflate + 4, inflate + 4);
                RepaintBounds(bounds);
            }
        }

        /// <summary>"Clear": the shape list empties in one step; the editor stays open. No confirmation - nothing is lost that Ctrl+Z cannot bring back.</summary>
        private void ClearAll()
        {
            CancelTextInput();
            if (!_history.Clear()) return;
            PruneRedactionCache();
            SyncHistoryButtons();
            RepaintAll();
        }

        /// <summary>Ctrl+Z: undo the last action - a commit, an eraser removal, or Clear.</summary>
        private void Undo()
        {
            CommitTextInput();
            if (!_history.Undo()) return;
            PruneRedactionCache();
            SyncHistoryButtons();
            RepaintAll();
        }

        /// <summary>Ctrl+Y / Ctrl+Shift+Z: redo the last undone action.</summary>
        private void Redo()
        {
            CommitTextInput();
            if (!_history.Redo()) return;
            PruneRedactionCache();
            SyncHistoryButtons();
            RepaintAll();
        }

        private void PruneRedactionCache()
        {
            if (_redactionCache.Count == 0) return;
            var active = new HashSet<AnnotationShape>(_history.Shapes);
            var dead = new List<AnnotationShape>();
            foreach (KeyValuePair<AnnotationShape, (Bitmap Patch, Rectangle Rect)> pair in _redactionCache)
            {
                if (!active.Contains(pair.Key))
                    dead.Add(pair.Key);
            }
            foreach (AnnotationShape key in dead)
            {
                _redactionCache[key].Patch.Dispose();
                _redactionCache.Remove(key);
            }
        }

        private void ClearRedactionCache()
        {
            foreach ((Bitmap patch, Rectangle _) in _redactionCache.Values)
                patch.Dispose();
            _redactionCache.Clear();
        }

        // ---- Finishing --------------------------------------------------------------------------

        /// <summary>OK (button or Enter): compose, hand over, close. The frame and the editor dispose on the caller's path.</summary>
        private void Ok()
        {
            if (_finished) return;
            CommitTextInput();
            Bitmap composed = AnnotationComposer.Compose(_frame, _virtual, _region, _history.Shapes, _strokeWidth);
            ClearRedactionCache();
            // The frame is dead the moment the copy exists - the composed image is the delivery.
            _frame.Dispose();
            _frameDisposed = true;
            Finish();
            Delivered?.Invoke(composed);
        }

        /// <summary>Cancel (button, Esc, focus lost, the display changed): the capture is gone entirely.</summary>
        public void Cancel()
        {
            if (_finished) return;
            CancelTextInput();
            ClearRedactionCache();
            _frame.Dispose();
            _frameDisposed = true;
            Finish();
            Cancelled?.Invoke();
        }

        private void Finish()
        {
            if (_finished) return;
            _finished = true;
            CancelTextInput();
            foreach (MonitorWindow window in _windows) window.Hide();
            _toolbar.Hide();
            // The foreground returns to the window the user came from; like the overlay's dispose,
            // the windows' own disposal is the caller's next UI-thread step.
        }

        public void Dispose()
        {
            _finished = true;
            CancelTextInput();
            ClearRedactionCache();
            foreach (MonitorWindow window in _windows) window.Dispose();
            _windows.Clear();
            if (!_frameDisposed) _frame.Dispose();
            _toolbar.Dispose();
        }

        // ---- Per-monitor window (the private copy of the overlay's MonitorWindow core) ----------

        private void Paint(MonitorWindow window, Graphics g, Rectangle clip)
        {
            Rectangle monitor = window.Monitor;
            // The frozen frame, 1:1 - only the part that needs painting.
            var source = new Rectangle(clip.X + monitor.X - _virtual.X, clip.Y + monitor.Y - _virtual.Y, clip.Width, clip.Height);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_frame, clip, source, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;
            g.PixelOffsetMode = PixelOffsetMode.Default;

            // Area mode: the chosen region at full brightness, everything outside dimmed (the S0026
            // dimming fill), a 1px outline on the region edge - the user sees exactly what OK will
            // deliver. Full mode: everything at full brightness, no veil.
            if (_region.HasValue)
            {
                Rectangle slice = ScreenCapture.MonitorSlice(_region.Value, monitor);
                using (var veil = new SolidBrush(ThemePalette.CaptureVeil))
                using (var outside = new Region(clip))
                {
                    if (!slice.IsEmpty) outside.Exclude(slice);
                    g.FillRegion(veil, outside);
                }
                Rectangle local = new Rectangle(_region.Value.X - monitor.X, _region.Value.Y - monitor.Y,
                    _region.Value.Width, _region.Value.Height);
                using (var outline = new Pen(ThemePalette.CaptureFrame, 1f))
                    g.DrawRectangle(outline, local.X, local.Y, local.Width - 1, local.Height - 1);
            }

            // Shapes in commit order, then the in-progress drag preview. Shape coordinates are
            // virtual-screen pixels: translate so they land on this window's client area.
            g.TranslateTransform(-monitor.X, -monitor.Y);
            foreach (AnnotationShape shape in _history.Shapes)
            {
                if (shape.IsRedaction)
                    DrawCommittedRedactionPreview(g, shape);
                else
                    shape.Draw(g, _strokeWidth);
            }

            if (_dragging)
                DrawLivePreview(g, ScreenCapture.CursorPosition());

            g.ResetTransform();
        }

        private void DrawCommittedRedactionPreview(Graphics g, AnnotationShape shape)
        {
            if (!_redactionCache.TryGetValue(shape, out (Bitmap Patch, Rectangle Rect) entry))
            {
                int blockSize = shape.RedactionBlockSize > 0 ? shape.RedactionBlockSize : _redactionBlockSize;
                Bitmap? patch = AnnotationRedactor.CreatePatch(
                    _frame, _virtual, shape.Bounds, shape.RedactionMode, blockSize, out Rectangle clamped);
                if (patch == null) return;
                entry = (patch, clamped);
                _redactionCache[shape] = entry;
            }
            g.DrawImageUnscaled(entry.Patch, entry.Rect.X, entry.Rect.Y);
        }

        private void DrawLivePreview(Graphics g, Point current)
        {
            if (_tool == AnnotationTool.Freehand || _tool == AnnotationTool.Highlighter)
            {
                var pts = new List<Point>(_freehandPoints.Count + 1);
                pts.AddRange(_freehandPoints);
                if (pts.Count == 0 || pts[pts.Count - 1] != current)
                    pts.Add(current);
                if (pts.Count >= 2)
                {
                    AnnotationKind kind = _tool == AnnotationTool.Highlighter
                        ? AnnotationKind.Highlighter
                        : AnnotationKind.Freehand;
                    AnnotationShape.CreateFreehand(kind, pts, _ink, _strokeWidth, _nextIndex)
                        .Draw(g, _strokeWidth);
                }
                return;
            }

            if (_tool == AnnotationTool.Redact)
            {
                Rectangle bounds = ScreenCapture.Normalize(_anchor, current);
                if (bounds.Width > 0 && bounds.Height > 0)
                {
                    using Bitmap? patch = AnnotationRedactor.CreatePatch(
                        _frame, _virtual, bounds, _redactionMode, _redactionBlockSize, out Rectangle clamped);
                    if (patch != null)
                        g.DrawImageUnscaled(patch, clamped.X, clamped.Y);
                    using var guide = new Pen(ThemePalette.CaptureFrame, 1f) { DashStyle = DashStyle.Dash };
                    g.DrawRectangle(guide, bounds.X, bounds.Y, Math.Max(1, bounds.Width - 1), Math.Max(1, bounds.Height - 1));
                }
                return;
            }

            if (_tool == AnnotationTool.Text || _tool == AnnotationTool.StepBadge || _tool == AnnotationTool.Eraser)
                return;

            new AnnotationShape(KindOf(_tool), _anchor, current, _ink, _nextIndex, _strokeWidth)
                .Draw(g, _strokeWidth);
        }

        /// <summary>
        /// One monitor's borderless, topmost window, covering exactly its bounds in physical pixels -
        /// the overlay's MonitorWindow with the editor's mouse and paint on top.
        /// </summary>
        private sealed class MonitorWindow : Form
        {
            private const int WM_DISPLAYCHANGE = 0x007E;
            private const int WM_DPICHANGED = 0x02E0;
            private readonly AnnotationEditor _owner;

            public MonitorWindow(AnnotationEditor owner, Rectangle monitor)
            {
                _owner = owner;
                Monitor = monitor;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                TopMost = true;
                StartPosition = FormStartPosition.Manual;
                AutoScaleMode = AutoScaleMode.None;
                Bounds = monitor;
                KeyPreview = true;
                Cursor = Cursors.Cross;
                Text = "CyrFlip";
                ContextHelpUi.Attach(this);
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            }

            public Rectangle Monitor { get; }

            public void InvalidateVirtual(Rectangle area)
            {
                if (area.IsEmpty || !IsHandleCreated) return;
                Rectangle local = Rectangle.Intersect(area, Monitor);
                if (local.IsEmpty) return;
                local.Offset(-Monitor.X, -Monitor.Y);
                Invalidate(local);
            }

            protected override void OnPaint(PaintEventArgs e) => _owner.Paint(this, e.Graphics, e.ClipRectangle);

            protected override void OnPaintBackground(PaintEventArgs e) { }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    // WinForms captures the mouse for the window the press landed on, so the drag goes
                    // on when the pointer crosses onto another monitor.
                    Capture = true;
                    _owner.BeginDrag(this, ScreenCapture.CursorPosition());
                }
            }

            protected override void OnMouseMove(MouseEventArgs e) => _owner.TrackDrag(ScreenCapture.CursorPosition());

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) _owner.EndDrag(ScreenCapture.CursorPosition());
            }

            /// <summary>Every key the editor knows, before WinForms spends an arrow on focus navigation.</summary>
            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (CaptureHelpLayer.HandleKey(this, keyData)) return true;
                if (keyData == Keys.F1) { ContextHelp.Open(this); return true; }

                if (_owner.HasActiveTextInput)
                {
                    if (keyData == Keys.Enter)
                    {
                        _owner.CommitTextInput();
                        return true;
                    }
                    if (keyData == Keys.Escape)
                    {
                        _owner.CancelTextInput();
                        return true;
                    }
                    return base.ProcessCmdKey(ref msg, keyData);
                }

                switch (keyData)
                {
                    case Keys.Escape:
                        _owner.Cancel();
                        return true;
                    case Keys.Enter:
                        _owner.Ok();
                        return true;
                    case Keys.Control | Keys.Z:
                        _owner.Undo();
                        return true;
                    case Keys.Control | Keys.Y:
                    case Keys.Control | Keys.Shift | Keys.Z:
                        _owner.Redo();
                        return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }

            /// <summary>
            /// Windows raised this window above the toolbar as it activated. One message later, so the
            /// raise lands after the system's own z-order change rather than before it.
            /// </summary>
            protected override void OnActivated(EventArgs e)
            {
                base.OnActivated(e);
                if (IsHandleCreated) BeginInvoke(new Action(_owner.RaiseToolbar));
            }

            /// <summary>
            /// The foreground left the editor for something that is not one of its own windows
            /// (Alt+Tab, the Win key, a UAC prompt) - checked a message later, since activating one
            /// editor window deactivates another. The unsaved drawings are lost; the settings page's
            /// hint says so.
            /// </summary>
            protected override void OnDeactivate(EventArgs e)
            {
                base.OnDeactivate(e);
                if (IsHandleCreated) BeginInvoke(new Action(_owner.CheckFocus));
            }

            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case WM_DISPLAYCHANGE:
                        // The frozen frame no longer matches the screen.
                        _owner.Cancel();
                        break;
                    case WM_DPICHANGED:
                        // The window already covers its monitor in physical pixels; the suggested
                        // rectangle would rescale it. Keep the bounds and do not let WinForms rescale.
                        Bounds = Monitor;
                        m.Result = IntPtr.Zero;
                        return;
                }
                base.WndProc(ref m);
            }
        }

        private void CheckFocus()
        {
            if (_finished) return;
            IntPtr foreground = WindowInterop.GetForegroundWindow();
            foreach (MonitorWindow window in _windows)
                if (window.IsHandleCreated && window.Handle == foreground) return;
            // The toolbar counts as ours: clicking it must not cancel the capture.
            if (_toolbar.IsHandleCreated && _toolbar.Handle == foreground) return;
            if (_toolbar.ContainsFocus) return;
            Cancel();
        }
    }
}
