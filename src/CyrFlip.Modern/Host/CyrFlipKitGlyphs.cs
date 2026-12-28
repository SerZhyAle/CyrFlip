#if !NETFRAMEWORK
using System.Windows.Media;
using Sza.UiKit.Glyphs;
using Sza.UiKit.Host;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Exposes vocabulary glyphs (24x24 grid) as frozen WPF <see cref="Geometry"/> instances for
    /// <see cref="Sza.UiKit"/> controls by delegating standard mono ICON-SET glyphs to
    /// <see cref="KitGlyphPack.Default"/>. <see cref="Glyphs.All"/> remains intact for the net48
    /// WinForms renderer (<c>GlyphRenderer</c>).
    /// </summary>
    internal sealed class CyrFlipKitGlyphs : IKitGlyphProvider
    {
        private readonly KitGlyphPack _pack = KitGlyphPack.Default;

        public Geometry? TryGetGlyphGeometry(string glyphId)
        {
            if (string.IsNullOrEmpty(glyphId)) return null;
            return _pack.TryGetGlyphGeometry(glyphId);
        }
    }
}
#endif
