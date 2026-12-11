using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Migrator;

/// <summary>
/// Cross-engine deterministic canonical cell formatter for SQLite and PostgreSQL reconciliation.
/// </summary>
public static class CanonicalRowHasher
{
    /// <summary>
    /// Explicit canonical sentinel for SQL NULL / DBNull values, distinct from empty strings.
    /// </summary>
    public const string NullSentinel = "\0NULL\0";

    /// <summary>
    /// Formats a raw database cell value into an engine-independent canonical string representation
    /// guided by the target CLR column type.
    /// </summary>
    public static string FormatCell(object? rawValue, Type targetClrType)
    {
        ArgumentNullException.ThrowIfNull(targetClrType);

        if (rawValue is null || rawValue is DBNull)
        {
            return NullSentinel;
        }

        Type effectiveType = Nullable.GetUnderlyingType(targetClrType) ?? targetClrType;

        if (effectiveType.IsEnum)
        {
            Type enumUnderlying = Enum.GetUnderlyingType(effectiveType);
            object normalizedEnumValue = rawValue is string enumText && Enum.TryParse(effectiveType, enumText, ignoreCase: true, out object? parsedEnum)
                ? parsedEnum
                : rawValue;
            return FormatCell(normalizedEnumValue, enumUnderlying);
        }

        if (effectiveType == typeof(bool))
        {
            return FormatBoolean(rawValue);
        }

        if (effectiveType == typeof(sbyte) ||
            effectiveType == typeof(byte) ||
            effectiveType == typeof(short) ||
            effectiveType == typeof(ushort) ||
            effectiveType == typeof(int) ||
            effectiveType == typeof(uint) ||
            effectiveType == typeof(long))
        {
            return FormatSignedInteger(rawValue);
        }

        if (effectiveType == typeof(ulong))
        {
            return FormatUnsignedInteger(rawValue);
        }

        if (effectiveType == typeof(double))
        {
            return FormatDouble(rawValue);
        }

        if (effectiveType == typeof(float))
        {
            return FormatSingle(rawValue);
        }

        if (effectiveType == typeof(decimal))
        {
            return FormatDecimal(rawValue);
        }

        if (effectiveType == typeof(byte[]))
        {
            return FormatBinary(rawValue);
        }

        if (effectiveType == typeof(DateOnly))
        {
            return FormatLengthPrefixedString(NormalizeDateOnly(rawValue));
        }

        if (effectiveType == typeof(DateTime))
        {
            return FormatLengthPrefixedString(NormalizeDateTime(rawValue));
        }

        if (effectiveType == typeof(DateTimeOffset))
        {
            return FormatLengthPrefixedString(NormalizeDateTimeOffset(rawValue));
        }

        if (effectiveType == typeof(TimeSpan))
        {
            return FormatLengthPrefixedString(NormalizeTimeSpan(rawValue));
        }

        if (effectiveType == typeof(TimeOnly))
        {
            return FormatLengthPrefixedString(NormalizeTimeOnly(rawValue));
        }

        if (effectiveType == typeof(Guid))
        {
            return FormatLengthPrefixedString(NormalizeGuid(rawValue));
        }

        string text = rawValue switch
        {
            string s => s,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => rawValue.ToString() ?? string.Empty
        };

        return FormatLengthPrefixedString(text);
    }

    private static string FormatBoolean(object rawValue)
    {
        bool? normalized = rawValue switch
        {
            bool b => b,
            sbyte v => v switch { 0 => false, 1 => true, _ => null },
            byte v => v switch { 0 => false, 1 => true, _ => null },
            short v => v switch { 0 => false, 1 => true, _ => null },
            ushort v => v switch { 0 => false, 1 => true, _ => null },
            int v => v switch { 0 => false, 1 => true, _ => null },
            uint v => v switch { 0 => false, 1 => true, _ => null },
            long v => v switch { 0 => false, 1 => true, _ => null },
            ulong v => v switch { 0 => false, 1 => true, _ => null },
            decimal v => v == 0m ? false : v == 1m ? true : null,
            double v => v == 0.0 ? false : v == 1.0 ? true : null,
            float v => v == 0.0f ? false : v == 1.0f ? true : null,
            string s => ParseBooleanString(s),
            _ => null
        };

        return normalized switch
        {
            true => "B:1",
            false => "B:0",
            null => throw new FormatException($"Unsupported boolean representation of type '{rawValue.GetType().Name}'.")
        };
    }

    private static bool? ParseBooleanString(string value)
    {
        string trimmed = value.Trim();
        if (string.Equals(trimmed, "0", StringComparison.Ordinal) ||
            string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(trimmed, "1", StringComparison.Ordinal) ||
            string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return null;
    }

    private static string FormatSignedInteger(object rawValue)
    {
        long value = rawValue switch
        {
            sbyte v => v,
            byte v => v,
            short v => v,
            ushort v => v,
            int v => v,
            uint v => v,
            long v => v,
            ulong v when v <= long.MaxValue => (long)v,
            decimal v when v == decimal.Truncate(v) => decimal.ToInt64(v),
            double v when double.IsFinite(v) && v == Math.Truncate(v) => Convert.ToInt64(v),
            float v when float.IsFinite(v) && v == MathF.Truncate(v) => Convert.ToInt64(v),
            string s => long.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Unsupported signed integer representation of type '{rawValue.GetType().Name}'.")
        };

        return string.Concat("I:", value.ToString(CultureInfo.InvariantCulture));
    }

    private static string FormatUnsignedInteger(object rawValue)
    {
        ulong value = rawValue switch
        {
            byte v => v,
            ushort v => v,
            uint v => v,
            ulong v => v,
            sbyte v when v >= 0 => (ulong)v,
            short v when v >= 0 => (ulong)v,
            int v when v >= 0 => (ulong)v,
            long v when v >= 0 => (ulong)v,
            decimal v when v >= 0m && v == decimal.Truncate(v) => decimal.ToUInt64(v),
            string s => ulong.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Unsupported unsigned integer representation of type '{rawValue.GetType().Name}'.")
        };

        return string.Concat("I:", value.ToString(CultureInfo.InvariantCulture));
    }

    private static string FormatDouble(object rawValue)
    {
        double value = rawValue switch
        {
            double d => d,
            float f => f,
            decimal m => (double)m,
            sbyte v => v,
            byte v => v,
            short v => v,
            ushort v => v,
            int v => v,
            uint v => v,
            long v => v,
            ulong v => v,
            string s => double.Parse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Unsupported double representation of type '{rawValue.GetType().Name}'.")
        };

        if (value == 0.0)
        {
            value = 0.0;
        }

        return string.Concat("F:", value.ToString("R", CultureInfo.InvariantCulture));
    }

    private static string FormatSingle(object rawValue)
    {
        float value = rawValue switch
        {
            float f => f,
            double d => (float)d,
            decimal m => (float)m,
            sbyte v => v,
            byte v => v,
            short v => v,
            ushort v => v,
            int v => v,
            uint v => v,
            long v => v,
            ulong v => v,
            string s => float.Parse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Unsupported float representation of type '{rawValue.GetType().Name}'.")
        };

        if (value == 0.0f)
        {
            value = 0.0f;
        }

        return string.Concat("F:", value.ToString("R", CultureInfo.InvariantCulture));
    }

    private static string FormatDecimal(object rawValue)
    {
        decimal value = rawValue switch
        {
            decimal m => m,
            sbyte v => v,
            byte v => v,
            short v => v,
            ushort v => v,
            int v => v,
            uint v => v,
            long v => v,
            ulong v => v,
            double d => Convert.ToDecimal(d, CultureInfo.InvariantCulture),
            float f => Convert.ToDecimal(f, CultureInfo.InvariantCulture),
            string s => decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Unsupported decimal representation of type '{rawValue.GetType().Name}'.")
        };

        if (value == 0m)
        {
            return "M:0";
        }

        string formatted = value.ToString(CultureInfo.InvariantCulture);
        if (formatted.Contains('.', StringComparison.Ordinal))
        {
            formatted = formatted.TrimEnd('0').TrimEnd('.');
        }

        return string.Concat("M:", formatted);
    }

    private static string FormatBinary(object rawValue)
    {
        return rawValue switch
        {
            byte[] bytes => string.Concat("X:", Convert.ToHexString(bytes)),
            ReadOnlyMemory<byte> memory => string.Concat("X:", Convert.ToHexString(memory.Span)),
            ArraySegment<byte> segment => string.Concat("X:", Convert.ToHexString(segment.AsSpan())),
            _ => throw new FormatException($"Unsupported binary representation of type '{rawValue.GetType().Name}'.")
        };
    }

    private static string NormalizeDateOnly(object rawValue)
    {
        return rawValue switch
        {
            DateOnly d => d.ToString("O", CultureInfo.InvariantCulture),
            DateTime dt => DateOnly.FromDateTime(dt).ToString("O", CultureInfo.InvariantCulture),
            string s => DateOnly.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.None).ToString("O", CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Unsupported DateOnly representation of type '{rawValue.GetType().Name}'.")
        };
    }

    private static string NormalizeDateTime(object rawValue)
    {
        return rawValue switch
        {
            DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset dto => dto.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            string s => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToString("O", CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Unsupported DateTime representation of type '{rawValue.GetType().Name}'.")
        };
    }

    private static string NormalizeDateTimeOffset(object rawValue)
    {
        return rawValue switch
        {
            DateTimeOffset dto => dto.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            DateTime dt => new DateTimeOffset(dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt)
                .ToUniversalTime()
                .ToString("O", CultureInfo.InvariantCulture),
            string s => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                .ToUniversalTime()
                .ToString("O", CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Unsupported DateTimeOffset representation of type '{rawValue.GetType().Name}'.")
        };
    }

    private static string NormalizeTimeSpan(object rawValue)
    {
        return rawValue switch
        {
            TimeSpan ts => ts.ToString("c", CultureInfo.InvariantCulture),
            string s => TimeSpan.Parse(s, CultureInfo.InvariantCulture).ToString("c", CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Unsupported TimeSpan representation of type '{rawValue.GetType().Name}'.")
        };
    }

    private static string NormalizeTimeOnly(object rawValue)
    {
        return rawValue switch
        {
            TimeOnly t => t.ToString("O", CultureInfo.InvariantCulture),
            TimeSpan ts => TimeOnly.FromTimeSpan(ts).ToString("O", CultureInfo.InvariantCulture),
            string s => TimeOnly.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.None).ToString("O", CultureInfo.InvariantCulture),
            _ => throw new FormatException($"Unsupported TimeOnly representation of type '{rawValue.GetType().Name}'.")
        };
    }

    private static string NormalizeGuid(object rawValue)
    {
        return rawValue switch
        {
            Guid g => g.ToString("D"),
            byte[] bytes when bytes.Length == 16 => new Guid(bytes).ToString("D"),
            string s => Guid.Parse(s).ToString("D"),
            _ => throw new FormatException($"Unsupported Guid representation of type '{rawValue.GetType().Name}'.")
        };
    }

    private static string FormatLengthPrefixedString(string text)
    {
        int utf8ByteCount = Encoding.UTF8.GetByteCount(text);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"S:{utf8ByteCount}:{text}");
    }
}

/// <summary>
/// Streaming SHA-256 table hasher using unambiguous length-prefixed framing per row and per cell.
/// </summary>
public sealed class StreamingIncrementalTableHash : IDisposable
{
    private const int StackBufferLimitBytes = 512;

    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private bool _finished;
    private bool _disposed;

    /// <summary>
    /// Appends a single ordered row of canonical cell strings to the SHA-256 digest stream.
    /// </summary>
    public void AppendRow(ReadOnlySpan<string> canonicalCells)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished)
        {
            throw new InvalidOperationException("Cannot append rows after FinishHex has been called.");
        }

        Span<byte> lengthPrefix = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(lengthPrefix, canonicalCells.Length);
        _hash.AppendData(lengthPrefix);

        Span<byte> stackBuffer = stackalloc byte[StackBufferLimitBytes];
        for (int i = 0; i < canonicalCells.Length; i++)
        {
            string cell = canonicalCells[i] ?? CanonicalRowHasher.NullSentinel;
            int maxBytes = Encoding.UTF8.GetMaxByteCount(cell.Length);
            if (maxBytes <= StackBufferLimitBytes)
            {
                int written = Encoding.UTF8.GetBytes(cell.AsSpan(), stackBuffer);
                BinaryPrimitives.WriteInt32LittleEndian(lengthPrefix, written);
                _hash.AppendData(lengthPrefix);
                _hash.AppendData(stackBuffer[..written]);
            }
            else
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
                try
                {
                    int written = Encoding.UTF8.GetBytes(cell.AsSpan(), rented);
                    BinaryPrimitives.WriteInt32LittleEndian(lengthPrefix, written);
                    _hash.AppendData(lengthPrefix);
                    _hash.AppendData(rented.AsSpan(0, written));
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }
    }

    /// <summary>
    /// Finalizes the incremental hash and returns the lowercase hexadecimal SHA-256 digest.
    /// </summary>
    public string FinishHex()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished)
        {
            throw new InvalidOperationException("FinishHex has already been called.");
        }

        _finished = true;
        byte[] digest = _hash.GetHashAndReset();
        return Convert.ToHexStringLower(digest);
    }

    /// <summary>
    /// Releases the underlying cryptographic hash resources.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _hash.Dispose();
        _disposed = true;
    }
}
