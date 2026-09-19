using System;
using System.IO;
using System.Text;

namespace GameMain
{
    /// <summary>
    /// Uses the runtime's original numeric/date formatting, without allocating a
    /// string for each field. Keep the caller's type, format and provider intact:
    /// widening a float or changing culture can change recorded scientific data.
    /// </summary>
    internal static class CsvFormatting
    {
        public static StringBuilder Append(StringBuilder builder, double value,
            string format = null, IFormatProvider provider = null)
        {
            // F9 of any finite double fits (309 integral digits plus punctuation).
            Span<char> chars = stackalloc char[384];
            if (value.TryFormat(chars, out int count, format.AsSpan(), provider))
                return builder.Append(chars.Slice(0, count));
            // Unusually long custom formats/providers retain ToString semantics.
            return builder.Append(value.ToString(format, provider));
        }

        public static StringBuilder Append(StringBuilder builder, float value,
            string format = null, IFormatProvider provider = null)
        {
            Span<char> chars = stackalloc char[64];
            if (value.TryFormat(chars, out int count, format.AsSpan(), provider))
                return builder.Append(chars.Slice(0, count));
            return builder.Append(value.ToString(format, provider));
        }

        public static StringBuilder Append(StringBuilder builder, int value,
            string format = null, IFormatProvider provider = null)
        {
            Span<char> chars = stackalloc char[32];
            if (value.TryFormat(chars, out int count, format.AsSpan(), provider))
                return builder.Append(chars.Slice(0, count));
            return builder.Append(value.ToString(format, provider));
        }

        public static StringBuilder Append(StringBuilder builder, uint value,
            string format = null, IFormatProvider provider = null)
        {
            Span<char> chars = stackalloc char[32];
            if (value.TryFormat(chars, out int count, format.AsSpan(), provider))
                return builder.Append(chars.Slice(0, count));
            return builder.Append(value.ToString(format, provider));
        }

        public static StringBuilder Append(StringBuilder builder, long value,
            string format = null, IFormatProvider provider = null)
        {
            Span<char> chars = stackalloc char[32];
            if (value.TryFormat(chars, out int count, format.AsSpan(), provider))
                return builder.Append(chars.Slice(0, count));
            return builder.Append(value.ToString(format, provider));
        }

        public static StringBuilder Append(StringBuilder builder, ulong value,
            string format = null, IFormatProvider provider = null)
        {
            Span<char> chars = stackalloc char[32];
            if (value.TryFormat(chars, out int count, format.AsSpan(), provider))
                return builder.Append(chars.Slice(0, count));
            return builder.Append(value.ToString(format, provider));
        }

        public static StringBuilder Append(StringBuilder builder, DateTime value,
            string format = null, IFormatProvider provider = null)
        {
            Span<char> chars = stackalloc char[64];
            if (value.TryFormat(chars, out int count, format.AsSpan(), provider))
                return builder.Append(chars.Slice(0, count));
            return builder.Append(value.ToString(format, provider));
        }
    }

    /// <summary>
    /// One worker/session owns this buffer and its writer. The newline is captured
    /// at construction; these recorders never change it during a session. Copying
    /// the builder and newline into one array avoids both the final row string and
    /// an extra AutoFlush caused by separate Write(row)/WriteLine() calls.
    /// </summary>
    internal sealed class CsvLineBuffer
    {
        private readonly StreamWriter _writer;
        private readonly string _newLine;
        private char[] _characters;

        public CsvLineBuffer(StreamWriter writer, int initialCapacity = 2048)
        {
            _writer = writer ?? throw new ArgumentNullException(nameof(writer));
            if (initialCapacity < 1) throw new ArgumentOutOfRangeException(nameof(initialCapacity));
            _newLine = writer.NewLine;
            _characters = new char[initialCapacity];
        }

        public void WriteLine(StringBuilder builder)
        {
            int count = checked(builder.Length + _newLine.Length);
            if (_characters.Length < count)
            {
                int capacity = _characters.Length <= int.MaxValue / 2
                    ? Math.Max(count, _characters.Length * 2) : count;
                // Contents are completely overwritten; no need to copy the old row.
                _characters = new char[capacity];
            }
            builder.CopyTo(0, _characters, 0, builder.Length);
            _newLine.CopyTo(0, _characters, builder.Length, _newLine.Length);
            _writer.Write(_characters, 0, count);
        }
    }
}
