using System;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;

namespace CyrFlip
{
    /// <summary>
    /// The producing half of <c>TRAFFICLIGHT-SUMMARY</c> 0.1: the label-free answer of
    /// <c>trafficlight status --summary</c> as <c>trafficlight-summary.json</c> in the per-user data folder,
    /// never the machine-wide one (rule 1). One drain worker reads the board and writes it (rule 5), so the
    /// caller returns at once, two writes never race and the file is written only when the text changed. A
    /// failed write is swallowed and tried again by the next <see cref="Refresh"/>. The file exists only
    /// between <see cref="Start"/> and <see cref="Stop"/> (rules 4 and 6).
    /// </summary>
    internal sealed class TrafficLightSummaryFile
    {
        internal const string FileName = "trafficlight-summary.json";

        /// <summary>The one writer of the process; the exit paths reach it without a context.</summary>
        internal static readonly TrafficLightSummaryFile Shared = new TrafficLightSummaryFile(DataFolder.Current);

        private readonly string _folder;
        private readonly object _gate = new object();
        private Func<string>? _payload;
        private bool _dirty;
        private bool _draining;
        private string? _written;

        internal TrafficLightSummaryFile(string folder) => _folder = folder;

        private string FilePath => Path.Combine(_folder, FileName);

        /// <summary>The text of the file for one reading of the board.</summary>
        internal static string Serialize(TrafficLightEngine engine)
            => new JavaScriptSerializer().Serialize(AppCommandsTrafficLight.Summary(engine.Snapshot()));

        /// <summary>The module is on: publishes what <paramref name="payload"/> answers, asked on the worker.</summary>
        internal void Start(Func<string> payload)
        {
            lock (_gate)
            {
                _payload = payload;
                _written = null;
            }
            Refresh();
        }

        /// <summary>Something the summary says may have changed. Returns at once; ignored while stopped.</summary>
        internal void Refresh()
        {
            lock (_gate)
            {
                if (_payload == null) return;
                _dirty = true;
                if (_draining) return; // the running worker reads the board again before it stops
                _draining = true;
            }
            ThreadPool.QueueUserWorkItem(_ => Drain());
        }

        /// <summary>The module went off or CyrFlip is exiting: the file is removed. Idempotent.</summary>
        internal void Stop()
        {
            lock (_gate)
            {
                _payload = null;
                _dirty = false;
                _written = null;
            }
            // A write already in flight would otherwise recreate the file after the delete; one that outlasts
            // this wait is removed by the worker itself.
            Flush(TimeSpan.FromMilliseconds(250));
            Delete();
        }

        /// <summary>Waits until no write is pending or running; false on timeout.</summary>
        internal bool Flush(TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            lock (_gate)
            {
                while (_draining)
                {
                    TimeSpan left = deadline - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero || !Monitor.Wait(_gate, left))
                        return !_draining;
                }
                return true;
            }
        }

        private void Drain()
        {
            while (true)
            {
                Func<string> payload;
                string? written;
                lock (_gate)
                {
                    if (_payload == null || !_dirty)
                    {
                        _draining = false;
                        if (_payload == null) Delete();
                        Monitor.PulseAll(_gate);
                        return;
                    }
                    _dirty = false;
                    payload = _payload;
                    written = _written;
                }

                // Outside the lock: a refresh never waits on the board or the disk.
                string? text = null;
                bool ok = false;
                try
                {
                    text = payload();
                    ok = text == written || Write(text);
                }
                catch (Exception ex) { TrafficLightLog.Fault("summary-file", ex); }

                lock (_gate)
                {
                    // A Stop or a new Start during the write makes this result about nothing.
                    if (ok && ReferenceEquals(_payload, payload)) _written = text;
                }
            }
        }

        private bool Write(string text)
        {
            string temp = Path.Combine(_folder, FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                Directory.CreateDirectory(_folder);
                File.WriteAllText(temp, text); // UTF-8 without a BOM
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, null, ignoreMetadataErrors: true);
                else File.Move(temp, FilePath);
                return true;
            }
            catch (Exception ex)
            {
                TrafficLightLog.Fault("summary-write", ex);
                try { File.Delete(temp); } catch { /* best-effort, like the write */ }
                return false;
            }
        }

        private void Delete()
        {
            try { File.Delete(FilePath); }
            catch { /* best-effort; a missing folder means there is no file */ }
        }
    }
}
