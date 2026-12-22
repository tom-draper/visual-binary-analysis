using System.Runtime.InteropServices;
using System.Text;

namespace visual_binary_analysis.Pages
{
    public enum TextEncoding
    {
        UTF8,
        UTF32,
        Unicode,
        ASCII
    }

    /// <summary>A loaded file, viewed one page at a time without copying its bytes.</summary>
    public sealed class FileData(byte[] bytes)
    {
        public const int PageSize = 2048;

        public int Length => bytes.Length;
        public int PageCount => (int)(((long)bytes.Length + PageSize - 1) / PageSize);

        public ReadOnlySpan<byte> PageBytes(int pageIndex)
        {
            int start = pageIndex * PageSize;
            return bytes.AsSpan(start, Math.Min(PageSize, bytes.Length - start));
        }

        /// <summary>
        /// Decodes a page into one cell per byte. Each character sits at the offset of its first
        /// byte, and the cells of its remaining bytes are empty, so text lines up with the hex.
        /// Characters that cross a page boundary are decoded from the whole file.
        /// </summary>
        public string[] PageText(int pageIndex, TextEncoding encoding)
        {
            int start = pageIndex * PageSize;
            int end = Math.Min(bytes.Length, start + PageSize);
            string[] cells = new string[end - start];
            Array.Fill(cells, string.Empty);

            int position = CharacterStart(start, encoding);
            while (position < end)
            {
                string text = DecodeAt(position, encoding, out int consumed);
                if (position >= start)
                    cells[position - start] = text;
                position += consumed;
            }
            return cells;
        }

        /// <summary>Finds the first match at or after <paramref name="from"/>, or -1.</summary>
        public int IndexOf(ReadOnlySpan<byte> pattern, int from, TextEncoding encoding)
        {
            // Fixed-width code units can only match on their own alignment.
            int alignment = UnitSize(encoding);
            while (from < bytes.Length)
            {
                int offset = bytes.AsSpan(from).IndexOf(pattern);
                if (offset == -1)
                    return -1;
                int match = from + offset;
                if (match % alignment == 0)
                    return match;
                from = match + 1;
            }
            return -1;
        }

        /// <summary>Encodes search text, or returns null if the encoding cannot represent it.</summary>
        public static byte[]? Encode(string text, TextEncoding encoding)
        {
            return encoding switch
            {
                TextEncoding.ASCII => Ascii.IsValid(text) ? Encoding.ASCII.GetBytes(text) : null,
                TextEncoding.Unicode => Encoding.Unicode.GetBytes(text),
                TextEncoding.UTF32 => Encoding.UTF32.GetBytes(text),
                _ => Encoding.UTF8.GetBytes(text),
            };
        }

        private static int UnitSize(TextEncoding encoding)
        {
            return encoding switch
            {
                TextEncoding.Unicode => 2,
                TextEncoding.UTF32 => 4,
                _ => 1,
            };
        }

        // Steps back from a page start to the first byte of a character that spans it.
        private int CharacterStart(int start, TextEncoding encoding)
        {
            if (start == 0)
                return start;

            if (encoding == TextEncoding.UTF8)
            {
                int position = start;
                while (position > start - 3 && (bytes[position] & 0xC0) == 0x80)
                    position--;
                return position;
            }

            if (encoding == TextEncoding.Unicode && start + 1 < bytes.Length
                && char.IsLowSurrogate((char)BitConverter.ToUInt16(bytes, start))
                && char.IsHighSurrogate((char)BitConverter.ToUInt16(bytes, start - 2)))
                return start - 2;

            return start;
        }

        private string DecodeAt(int position, TextEncoding encoding, out int consumed)
        {
            ReadOnlySpan<byte> remaining = bytes.AsSpan(position);
            Rune rune;
            switch (encoding)
            {
                case TextEncoding.ASCII:
                    consumed = 1;
                    return remaining[0] < 0x80 ? ((char)remaining[0]).ToString() : "?";
                case TextEncoding.Unicode:
                    Rune.DecodeFromUtf16(MemoryMarshal.Cast<byte, char>(remaining[..Math.Min(4, remaining.Length)]), out rune, out int chars);
                    consumed = Math.Max(1, chars) * 2;
                    return rune.ToString();
                case TextEncoding.UTF32:
                    consumed = 4;
                    return remaining.Length >= 4 && Rune.TryCreate(BitConverter.ToInt32(remaining), out rune)
                        ? rune.ToString()
                        : Rune.ReplacementChar.ToString();
                default:
                    Rune.DecodeFromUtf8(remaining, out rune, out consumed);
                    return rune.ToString();
            }
        }
    }
}
