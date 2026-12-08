using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Pgvector;

namespace GuideAntsApi.DatabaseCopy;

/// <summary>
/// A fingerprint of a row's values that doesn't depend on provider types: integers of any width and decimals of any
/// scale compare by value, dates by ticks, and a pgvector value like the float array it holds.
/// </summary>
public static class RowFingerprint
{
    public static UInt128 Compute(IReadOnlyList<object?> values)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            foreach (var value in values)
            {
                Write(writer, value);
            }
        }

        var hash = SHA256.HashData(stream.ToArray());
        return BinaryPrimitives.ReadUInt128BigEndian(hash.AsSpan(0, 16));
    }

    public static string Key(IReadOnlyList<object?> keyValues)
        => string.Join('|', keyValues.Select(v => v switch
        {
            null => "NULL",
            Guid g => g.ToString("D"),
            DateTime d => d.Ticks.ToString(CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => Escape(v.ToString()),
        }));

    /// <summary>Escapes the separator and the escape character, so ("a|b","c") and ("a","b|c") are different keys.</summary>
    private static string Escape(string? text) => (text ?? "").Replace("\\", "\\\\").Replace("|", "\\|");

    private static void Write(BinaryWriter w, object? value)
    {
        switch (value)
        {
            case null:
                w.Write((byte)0);
                break;
            case string s:
                w.Write((byte)1);
                WriteBytes(w, Encoding.UTF8.GetBytes(s));
                break;
            case Guid g:
                w.Write((byte)2);
                w.Write(g.ToByteArray());
                break;
            case DateTime d:
                w.Write((byte)3);
                w.Write(d.Ticks);
                break;
            case bool b:
                w.Write((byte)4);
                w.Write(b);
                break;
            case byte or sbyte or short or ushort or int or uint or long:
                w.Write((byte)5);
                w.Write(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case decimal m:
                w.Write((byte)6);
                var normalized = m / 1.000000000000000000000000000000000m;
                WriteBytes(w, Encoding.UTF8.GetBytes(normalized.ToString(CultureInfo.InvariantCulture)));
                break;
            case float f:
                w.Write((byte)7);
                w.Write(BitConverter.SingleToInt32Bits(f));
                break;
            case double d:
                w.Write((byte)8);
                w.Write(BitConverter.DoubleToInt64Bits(d));
                break;
            case byte[] bytes:
                w.Write((byte)9);
                WriteBytes(w, bytes);
                break;
            case float[] floats:
                WriteFloats(w, floats);
                break;
            case Vector vector:
                WriteFloats(w, vector.ToArray());
                break;
            default:
                throw new NotSupportedException($"RowFingerprint doesn't support values of type {value.GetType()}.");
        }
    }

    private static void WriteBytes(BinaryWriter w, byte[] bytes)
    {
        w.Write(bytes.Length);
        w.Write(bytes);
    }

    private static void WriteFloats(BinaryWriter w, float[] floats)
    {
        w.Write((byte)10);
        w.Write(floats.Length);
        foreach (var f in floats)
        {
            w.Write(BitConverter.SingleToInt32Bits(f));
        }
    }
}
