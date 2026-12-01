using System.Buffers.Binary;
using System.Text;

namespace FieldProbe.Core;

/// <summary>A packet field: position, size, name, interpreted value and a short explanation.</summary>
public sealed record DecodedField(int Offset, int Length, string Name, string Value, string Note = "", int Level = 0);

/// <summary>Protocol layer (e.g. "Modbus TCP · MBAP", "S7comm · Parameters").</summary>
public sealed class DecodedLayer
{
    public DecodedLayer(string name) => Name = name;

    public string Name { get; }

    public List<DecodedField> Fields { get; } = new();
}

/// <summary>Packet decoded layer by layer, for the "Decode packet" window.</summary>
public sealed class DecodedFrame
{
    public DecodedFrame(string protocol) => Protocol = protocol;

    public string Protocol { get; }

    /// <summary>One-line summary (e.g. "Request · FC03 Read Holding Registers · HR:0, 4 registers").</summary>
    public string Summary { get; set; } = string.Empty;

    public List<DecodedLayer> Layers { get; } = new();

    public List<string> Warnings { get; } = new();

    /// <summary>Text to copy (packet report).</summary>
    public string ToReport(byte[] data)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{Protocol} · {Summary}");
        foreach (var warning in Warnings) sb.AppendLine(R.F("Core.Warning", warning));
        foreach (var layer in Layers)
        {
            sb.AppendLine().AppendLine($"[{layer.Name}]");
            foreach (var f in layer.Fields)
            {
                var bytes = f.Length > 0 && f.Offset + f.Length <= data.Length
                    ? string.Join(" ", data.Skip(f.Offset).Take(Math.Min(f.Length, 16)).Select(b => b.ToString("X2"))) + (f.Length > 16 ? " ..." : string.Empty)
                    : string.Empty;
                sb.Append(new string(' ', 2 + f.Level * 2)).Append($"{f.Offset,4}  {bytes,-24}  {f.Name}: {f.Value}");
                if (f.Note.Length > 0) sb.Append($"  ({f.Note})");
                sb.AppendLine();
            }
        }
        return sb.ToString();
    }
}

/// <summary>Drivers that can explain the bytes of their own traffic (log TX/RX).</summary>
public interface IFrameDecoder
{
    /// <summary>Decodes the packet; null when the format is not recognized.</summary>
    DecodedFrame? DecodeFrame(byte[] data, FrameDirection direction);
}

/// <summary>The packet ended earlier than the header promised.</summary>
public sealed class TruncatedFrameException : Exception
{
    public TruncatedFrameException(string message) : base(message) { }
}

/// <summary>
/// Sequential reader that walks through the packet, recording each field in the current layer.
/// If a byte is missing, throws <see cref="TruncatedFrameException"/> (the decoder marks the packet as incomplete).
/// </summary>
public sealed class FrameCursor
{
    private readonly byte[] _data;
    private DecodedLayer? _layer;

    public FrameCursor(byte[] data, DecodedFrame frame)
    {
        _data = data;
        Frame = frame;
    }

    public DecodedFrame Frame { get; }

    public byte[] Data => _data;

    public int Position { get; set; }

    public int Length => _data.Length;

    public int Remaining => _data.Length - Position;

    public void Layer(string name)
    {
        _layer = new DecodedLayer(name);
        Frame.Layers.Add(_layer);
    }

    public void Warn(string message) => Frame.Warnings.Add(message);

    private void Ensure(int count, string name)
    {
        if (count < 0 || Remaining < count)
            throw new TruncatedFrameException(R.F("Core.OPacoteTerminaAntesDo", name, count, Math.Max(0, Remaining)));
    }

    /// <summary>Records a field at the current position and advances.</summary>
    public void Field(int length, string name, string value, string note = "", int level = 0)
    {
        Ensure(length, name);
        AddAt(Position, length, name, value, note, level);
        Position += length;
    }

    /// <summary>Records a field at any position, without moving the cursor.</summary>
    public void AddAt(int offset, int length, string name, string value, string note = "", int level = 0)
    {
        if (_layer is null) Layer(R.T("Core.Pacote"));
        _layer!.Fields.Add(new DecodedField(offset, length, name, value, note, level));
    }

    // ---------- peek without recording ----------
    public byte PeekU8(int relative = 0)
    {
        Ensure(relative + 1, "byte");
        return _data[Position + relative];
    }

    public ushort PeekU16BE(int relative = 0)
    {
        Ensure(relative + 2, "word");
        return BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(Position + relative));
    }

    public ushort PeekU16LE(int relative = 0)
    {
        Ensure(relative + 2, "word");
        return BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(Position + relative));
    }

    // ---------- ler e registrar ----------
    public byte U8(string name, Func<byte, string>? text = null, string note = "", int level = 0)
    {
        Ensure(1, name);
        var v = _data[Position];
        Field(1, name, text?.Invoke(v) ?? v.ToString(), note, level);
        return v;
    }

    public ushort U16BE(string name, Func<ushort, string>? text = null, string note = "", int level = 0)
    {
        Ensure(2, name);
        var v = BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(Position));
        Field(2, name, text?.Invoke(v) ?? v.ToString(), note, level);
        return v;
    }

    public ushort U16LE(string name, Func<ushort, string>? text = null, string note = "", int level = 0)
    {
        Ensure(2, name);
        var v = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(Position));
        Field(2, name, text?.Invoke(v) ?? v.ToString(), note, level);
        return v;
    }

    public uint U32LE(string name, Func<uint, string>? text = null, string note = "", int level = 0)
    {
        Ensure(4, name);
        var v = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(Position));
        Field(4, name, text?.Invoke(v) ?? v.ToString(), note, level);
        return v;
    }

    public uint U32BE(string name, Func<uint, string>? text = null, string note = "", int level = 0)
    {
        Ensure(4, name);
        var v = BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(Position));
        Field(4, name, text?.Invoke(v) ?? v.ToString(), note, level);
        return v;
    }

    /// <summary>Block of bytes (value = hex, or the given text).</summary>
    public byte[] Bytes(int count, string name, string? value = null, string note = "", int level = 0)
    {
        Ensure(count, name);
        var bytes = _data.AsSpan(Position, count).ToArray();
        Field(count, name, value ?? HexOf(bytes, 24), note, level);
        return bytes;
    }

    /// <summary>Fixed-length ASCII text.</summary>
    public string Ascii(int count, string name, string note = "", int level = 0)
    {
        Ensure(count, name);
        var text = Printable(_data.AsSpan(Position, count));
        Field(count, name, $"\"{text}\"", note, level);
        return text;
    }

    /// <summary>The rest of the packet, as a single field.</summary>
    public void Rest(string name, string note = "", int level = 0)
    {
        if (Remaining > 0) Bytes(Remaining, name, null, note, level);
    }

    public static string HexOf(ReadOnlySpan<byte> bytes, int max = 32)
    {
        var shown = bytes.Length > max ? bytes[..max] : bytes;
        var sb = new StringBuilder();
        foreach (var b in shown)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(b.ToString("X2"));
        }
        if (bytes.Length > max) sb.Append($" ... (+{bytes.Length - max})");
        return sb.ToString();
    }

    public static string Printable(ReadOnlySpan<byte> bytes)
    {
        var sb = new StringBuilder(bytes.Length);
        foreach (var b in bytes) sb.Append((b is >= 0x20 and < 0x7F) ? (char)b : '·');
        return sb.ToString();
    }

    public static string Hex8(byte v) => $"0x{v:X2}";

    public static string Hex16(ushort v) => $"0x{v:X4}";

    public static string Hex32(uint v) => $"0x{v:X8}";
}

/// <summary>Runs a decoder, guarding against a truncated or malformed packet.</summary>
public static class FrameDecoding
{
    public static DecodedFrame Run(string protocol, byte[] data, Action<FrameCursor> decode)
    {
        var frame = new DecodedFrame(protocol);
        var cursor = new FrameCursor(data, frame);
        try
        {
            decode(cursor);
            if (cursor.Remaining > 0 && cursor.Position > 0)
            {
                cursor.Layer(R.T("Core.BytesNaoInterpretados"));
                cursor.Rest(R.T("Core.Restante"), R.T("Core.ODecodificadorNaoReconheceuEsta"));
            }
        }
        catch (TruncatedFrameException ex)
        {
            frame.Warnings.Add(R.T("Core.PacoteIncompleto") + ErrorText.Of(ex));
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or InvalidOperationException)
        {
            frame.Warnings.Add(R.T("Core.NaoFoiPossivelDecodificarO") + ErrorText.Of(ex));
        }
        return frame;
    }
}
