using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;

namespace CyrFlip
{
    /// <summary>One recognized word and where it stands, in the recognized picture's pixels.</summary>
    internal sealed class OcrWord
    {
        public OcrWord(string text, Rectangle box)
        {
            Text = text ?? ""; Box = box;
        }

        public string Text { get; }
        public Rectangle Box { get; }
    }

    /// <summary>One recognized line.</summary>
    internal sealed class OcrLine
    {
        public OcrLine(IReadOnlyList<OcrWord> words)
        {
            Words = words;
        }

        public IReadOnlyList<OcrWord> Words { get; }
        public string Text => string.Join(" ", Words.Select(w => w.Text));
    }

    /// <summary>A place where the searched text stands: the box of the words it spans, and their line.</summary>
    internal sealed class TextMatch
    {
        public TextMatch(Rectangle box, string line)
        {
            Box = box; Line = line;
        }

        public Rectangle Box { get; }
        public string Line { get; }
    }

    /// <summary>
    /// Finding a text in what the recognition read (ticket CYRFLP-0228), pure. The comparison forgives what a reader of
    /// screen text gets wrong: letter case, spaces (words split or joined, and languages written without them), the
    /// Russian yo, and Latin and Cyrillic letters that look alike.
    /// </summary>
    internal static class PictureText
    {
        /// <summary>The folded form both sides are compared in; white space is gone.</summary>
        public static string Fold(string text)
        {
            var folded = new StringBuilder(text.Length);
            foreach (char c in text)
                if (!char.IsWhiteSpace(c)) folded.Append(Fold(c));
            return folded.ToString();
        }

        private static char Fold(char c)
        {
            char lower = char.ToLowerInvariant(c);
            switch (lower)
            {
                case 'а': return 'a';
                case 'е':
                case 'ё': return 'e';
                case 'о': return 'o';
                case 'р': return 'p';
                case 'с': return 'c';
                case 'у': return 'y';
                case 'х': return 'x';
                case 'і': return 'i';
                default: return lower;
            }
        }

        /// <summary>Every place in every line, left to right, not overlapping. A text is found within one line.</summary>
        public static List<TextMatch> Find(IReadOnlyList<OcrLine> lines, string query)
        {
            var matches = new List<TextMatch>();
            string wanted = Fold(query);
            if (wanted.Length == 0) return matches;

            foreach (OcrLine line in lines)
            {
                var text = new StringBuilder();
                var wordOf = new List<int>();
                for (int w = 0; w < line.Words.Count; w++)
                {
                    foreach (char c in Fold(line.Words[w].Text))
                    {
                        text.Append(c);
                        wordOf.Add(w);
                    }
                }

                string all = text.ToString();
                for (int at = all.IndexOf(wanted, StringComparison.Ordinal); at >= 0;
                     at = all.IndexOf(wanted, at + wanted.Length, StringComparison.Ordinal))
                {
                    Rectangle box = line.Words[wordOf[at]].Box;
                    for (int w = wordOf[at] + 1; w <= wordOf[at + wanted.Length - 1]; w++)
                        box = Rectangle.Union(box, line.Words[w].Box);
                    // Twice inside one word is one place: the box is all the recognition can say.
                    if (matches.Count == 0 || matches[matches.Count - 1].Box != box)
                        matches.Add(new TextMatch(box, line.Text));
                }
            }
            return matches;
        }

        private static string ScriptOfText(string text)
        {
            foreach (char c in text)
            {
                if (!char.IsLetter(c)) continue;
                if (c >= 'Ͱ' && c <= 'Ͽ') return "Grek";
                if (c >= 'Ѐ' && c <= 'ԯ') return "Cyrl";
                if (c >= '֐' && c <= '׿') return "Hebr";
                if (c >= '؀' && c <= 'ࣿ') return "Arab";
                if (c >= 'ऀ' && c <= 'ॿ') return "Deva";
                if (c >= 'ঀ' && c <= '৿') return "Beng";
                if (c >= '฀' && c <= '๿') return "Thai";
                if (c >= '가' && c <= '힯') return "Hang";
                if (c >= '぀' && c <= '鿿') return "Hani";
                return "Latn";
            }
            return "Latn";
        }

        private static string ScriptOfLanguage(string tag)
        {
            string primary = tag.Split('-')[0].ToLowerInvariant();
            switch (primary)
            {
                case "ru": case "uk": case "be": case "bg": case "mk": case "kk": case "ky": case "tg": case "mn": return "Cyrl";
                case "sr": return tag.IndexOf("Latn", StringComparison.OrdinalIgnoreCase) >= 0 ? "Latn" : "Cyrl";
                case "el": return "Grek";
                case "he": return "Hebr";
                case "ar": case "fa": case "ur": case "ps": return "Arab";
                case "hi": case "mr": case "ne": return "Deva";
                case "bn": return "Beng";
                case "th": return "Thai";
                case "ko": return "Hang";
                case "zh": case "ja": return "Hani";
                default: return "Latn";
            }
        }

        /// <summary>The installed recognizers, those of the searched text's script first, Windows' order kept inside each half.</summary>
        public static List<string> LanguageOrder(IReadOnlyList<string> installed, string query)
        {
            string script = ScriptOfText(query);
            var order = installed.Where(tag => ScriptOfLanguage(tag) == script).ToList();
            order.AddRange(installed.Where(tag => ScriptOfLanguage(tag) != script));
            return order;
        }

        /// <summary>The installed recognizer a <c>--language</c> names: the whole tag, else the first of its language.</summary>
        public static string? Pick(IReadOnlyList<string> installed, string asked)
        {
            string wanted = asked.Trim();
            string? exact = installed.FirstOrDefault(tag => string.Equals(tag, wanted, StringComparison.OrdinalIgnoreCase));
            if (exact != null || wanted.IndexOf('-') >= 0) return exact;
            return installed.FirstOrDefault(tag => string.Equals(tag.Split('-')[0], wanted, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The size the picture is read at: doubled when that stays small, since screen text of 11 to 12 pixels is read
        /// poorly, and brought under the recognizer's largest side when it is over it.
        /// </summary>
        public static double ReadingScale(int width, int height, int maxSide)
        {
            int side = Math.Max(width, height);
            if (maxSide > 0 && side > maxSide) return (double)maxSide / side;
            bool small = (long)width * height <= 4L * 1000 * 1000 && (maxSide <= 0 || side * 2 <= maxSide);
            return small ? 2.0 : 1.0;
        }
    }
}
