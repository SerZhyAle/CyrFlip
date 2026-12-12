#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Windows.Media;
using Sza.UiKit.Host;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Exposes CyrFlip's vendored <see cref="Glyphs.All"/> SVG paths (24x24 grid) as frozen WPF
    /// <see cref="Geometry"/> instances for <see cref="Sza.UiKit"/> controls.
    /// </summary>
    internal sealed class CyrFlipKitGlyphs : IKitGlyphProvider
    {
        private readonly Dictionary<string, GlyphRecord> _records;
        private readonly Dictionary<string, Geometry?> _cache = new Dictionary<string, Geometry?>(StringComparer.Ordinal);
        private readonly object _gate = new object();

        public CyrFlipKitGlyphs()
        {
            _records = new Dictionary<string, GlyphRecord>(Glyphs.All.Length, StringComparer.Ordinal);
            foreach (GlyphRecord record in Glyphs.All)
                _records[record.Id] = record;
        }

        public Geometry? TryGetGlyphGeometry(string glyphId)
        {
            if (string.IsNullOrEmpty(glyphId)) return null;
            lock (_gate)
            {
                if (_cache.TryGetValue(glyphId, out Geometry? cached)) return cached;
                Geometry? built = Build(glyphId);
                _cache[glyphId] = built;
                return built;
            }
        }

        private Geometry? Build(string glyphId)
        {
            string pathData;
            bool evenOdd;
            float[]? transform = null;
            if (_records.TryGetValue(glyphId, out GlyphRecord? record))
            {
                pathData = record.PathData;
                evenOdd = record.EvenOdd;
                transform = record.Transform;
            }
            else
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(pathData)) return null;
            try
            {
                Geometry parsed = Geometry.Parse(pathData);
                PathGeometry path = parsed as PathGeometry ?? PathGeometry.CreateFromGeometry(parsed);
                PathGeometry clone = path.Clone();
                clone.FillRule = evenOdd ? FillRule.EvenOdd : FillRule.Nonzero;
                if (transform is { Length: 6 } m)
                {
                    var tx = new MatrixTransform(m[0], m[1], m[2], m[3], m[4], m[5]);
                    tx.Freeze();
                    clone.Transform = tx;
                }
                clone.Freeze();
                return clone;
            }
            catch
            {
                return null;
            }
        }
    }
}
#endif
