using System.Text;

namespace Hotline.Core.Processes;

/// <summary>A program printed more than Hotline reads at once (one line, or a whole output).</summary>
public sealed class OutputTooLongException : IOException
{
    public OutputTooLongException(int maxChars) : this(maxChars, "characters") { }
    internal OutputTooLongException(int limit, string unit) : base($"output longer than {limit} {unit}") { }
}

/// <summary>
/// Reads lines like <see cref="StreamReader.ReadLineAsync(CancellationToken)"/> (\n, \r\n or \r ends one), but a line
/// longer than <paramref name="maxChars"/> throws instead of growing: a CLI printing without a newline must not take
/// all memory.
/// </summary>
public sealed class BoundedLineReader(TextReader reader, int maxChars)
{
    private readonly char[] _buffer = new char[4096];
    private int _pos, _length;
    private bool _skipNewline; // the last line ended in \r: a \n right after it belongs to that line
    private StringBuilder? _partial; // the start of a line that spans reads: kept here so a cancelled read doesn't lose it

    /// <summary>Next line, or null at the end.</summary>
    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        while (true)
        {
            if (_pos == _length)
            {
                _length = await reader.ReadAsync(_buffer.AsMemory(), ct);
                _pos = 0;
                if (_length == 0) return TakePartial(); // an unterminated last line, or the end
            }
            if (_skipNewline)
            {
                _skipNewline = false;
                if (_buffer[_pos] == '\n') { _pos++; continue; }
            }
            var start = _pos;
            while (_pos < _length && _buffer[_pos] is not ('\n' or '\r')) _pos++;
            var count = _pos - start;
            if ((_partial?.Length ?? 0) + count > maxChars) { _partial = null; throw new OutputTooLongException(maxChars); }
            if (_pos == _length)
            {
                (_partial ??= new StringBuilder()).Append(_buffer, start, count);
                continue;
            }
            _skipNewline = _buffer[_pos++] == '\r';
            if (_partial is null) return new string(_buffer, start, count);
            _partial.Append(_buffer, start, count);
            return TakePartial();
        }
    }

    private string? TakePartial()
    {
        var text = _partial?.ToString();
        _partial = null;
        return text;
    }

    /// <summary>Caps the first UTF-8 line's bytes before decoding. May read past the line ending.</summary>
    internal static async Task<string?> ReadUtf8LineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        var buffer = new byte[maxBytes + 1]; // one byte to distinguish a line at the limit from one over it
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0) break;
            var newline = buffer.AsSpan(length, read).IndexOfAny((byte)'\r', (byte)'\n');
            if (newline >= 0)
            {
                var lineLength = length + newline;
                return Decode(lineLength);
            }
            length += read;
        }
        if (length > maxBytes) throw new OutputTooLongException(maxBytes, "bytes");
        return length == 0 ? null : Decode(length);

        string Decode(int count)
        {
            var line = buffer.AsSpan(0, count);
            if (line.StartsWith(Encoding.UTF8.Preamble)) line = line[Encoding.UTF8.Preamble.Length..];
            return Encoding.UTF8.GetString(line);
        }
    }

    /// <summary>The whole output, or <see cref="OutputTooLongException"/> past <paramref name="maxChars"/>.</summary>
    public static async Task<string> ReadToEndAsync(TextReader reader, int maxChars, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            if (sb.Length + read > maxChars) throw new OutputTooLongException(maxChars);
            sb.Append(buffer, 0, read);
        }
        return sb.ToString();
    }
}
