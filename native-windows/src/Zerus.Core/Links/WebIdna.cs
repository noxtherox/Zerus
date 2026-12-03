using System.Text;

namespace Zerus.Core.Links;

/// <summary>
/// Port of WebURL 0.4.2's <c>IDNA.toASCII</c> (swift-url Sources/IDNA), the
/// UTS #46 processing the Mac's <c>MacWebAddress</c> runs on non-ASCII hosts
/// and hosts with <c>xn--</c> labels. Parameters are fixed as in WebURL:
/// Nontransitional, CheckHyphens false, CheckBidi true, CheckJoiners true,
/// UseSTD3ASCIIRules false, VerifyDnsLength false. The mapping and validation
/// data are WebURL's own generated Unicode 14 tables (<see cref="WebIdnaData"/>),
/// so results do not depend on the Unicode version of Windows or ICU.
/// Normalization uses <see cref="string.Normalize(NormalizationForm)"/>: the
/// buffers it sees hold only characters assigned in Unicode 14 (anything else
/// is disallowed before or rejected after normalization), and NFC is stable
/// for assigned characters across Unicode versions. If the system normalizer
/// rejects text WebURL would accept, <see cref="NotSupportedException"/> is
/// thrown rather than guessing.
/// </summary>
internal static class WebIdna
{
    /// <summary>The domain as ASCII, or null when processing fails.</summary>
    internal static string? ToAscii(ReadOnlySpan<byte> utf8)
    {
        if (Map(utf8) is not { } scalars)
        {
            return null;
        }
        var output = new StringBuilder();
        var bidiDomain = false;
        var bidiFailure = false;
        var label = new List<int>();
        bool Emit(bool trailingDot)
        {
            var decoded = PunycodeDecode(label, out var count);
            if (decoded is null)
            {
                return false;
            }
            var wasDecoded = decoded.Value;
            var span = label.GetRange(0, count);
            if (!Validate(span, !wasDecoded, ref bidiDomain, ref bidiFailure))
            {
                return false;
            }
            if (bidiDomain && bidiFailure)
            {
                return false;
            }
            if (!PunycodeEncode(span, output))
            {
                return false;
            }
            if (trailingDot)
            {
                output.Append('.');
            }
            return true;
        }
        foreach (var scalar in scalars)
        {
            if (scalar != '.')
            {
                label.Add(scalar);
            }
            else
            {
                if (!Emit(true))
                {
                    return null;
                }
                label.Clear();
            }
        }
        if (label.Count > 0 && !Emit(false))
        {
            return null;
        }
        return output.ToString();
    }

    // MARK: - Mapping and normalization

    /// <summary>Decodes UTF-8, maps every scalar, then normalizes the whole
    /// buffer to NFC. Null on invalid UTF-8 or a disallowed scalar.</summary>
    private static List<int>? Map(ReadOnlySpan<byte> utf8)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(utf8);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        var mapped = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var scalar = (uint)rune.Value;
            var (word, start) = Lookup(scalar);
            switch (word >> 28)
            {
                case 0 or 1 or 2:
                    Append(mapped, scalar);
                    break;
                case 3 or 4:
                    switch ((word >> 24) & 0b11)
                    {
                        case 1:
                            Append(mapped, word & 0x00FF_FFFF);
                            break;
                        case 2:
                            Append(mapped, (word & 0x00FF_FFFF) + (scalar - start));
                            break;
                        case 3:
                            var offset = (int)((word >> 8) & 0xFFFF);
                            var length = (int)(word & 0xFF);
                            foreach (var replacement in WebIdnaData.Replacements.Slice(offset, length))
                            {
                                Append(mapped, replacement);
                            }
                            break;
                        default:
                            return null;
                    }
                    break;
                case 5:
                    break;
                default:
                    return null;
            }
        }
        string normalized;
        try
        {
            normalized = mapped.ToString().Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            // Every scalar here is valid in Unicode 14; a Windows normalizer
            // that rejects one cannot reproduce the Mac.
            throw new NotSupportedException("The system normalizer rejected an IDNA-valid host.");
        }
        var result = new List<int>(normalized.Length);
        foreach (var rune in normalized.EnumerateRunes())
        {
            result.Add(rune.Value);
        }
        return result;
    }

    private static void Append(StringBuilder builder, uint scalar) => builder.Append(new Rune(scalar).ToString());

    /// <summary>WebURL's <c>CodePointDatabase</c> lookup: the entry with the
    /// largest start not above the scalar, and that start.</summary>
    private static (uint Word, uint Start) Lookup(uint scalar)
    {
        var starts = WebIdnaData.MapStarts;
        var index = LastAtOrBelow(starts, scalar);
        return (WebIdnaData.MapData[index], starts[index]);
    }

    private static int LastAtOrBelow(ReadOnlySpan<uint> starts, uint value)
    {
        int low = 0, high = starts.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (value >= starts[middle]) low = middle + 1;
            else high = middle;
        }
        return low - 1;
    }

    private static byte Flags(int scalar) => WebIdnaData.ValidationData[LastAtOrBelow(WebIdnaData.ValidationStarts, (uint)scalar)];

    // MARK: - Validation

    private const int BidiL = 0, BidiRorAL = 1, BidiAN = 2, BidiEN = 3, BidiESorCSorETorONorBN = 4, BidiNSM = 5;
    private const int JoinT = 1, JoinD = 2, JoinL = 3, JoinR = 4;

    private static int Bidi(byte flags) => flags & 0b0000_0111;
    private static int Joining(byte flags) => (flags & 0b0011_1000) >> 3;
    private static bool IsVirama(byte flags) => (flags & 0b0100_0000) != 0;
    private static bool IsMark(byte flags) => (flags & 0b1000_0000) != 0;

    private static bool IsValidForDomain(int scalar) => (Lookup((uint)scalar).Word >> 28) is 0 or 1 or 2;

    private static bool IsNfc(List<int> label)
    {
        var builder = new StringBuilder(label.Count);
        foreach (var scalar in label)
        {
            if (!Rune.IsValid(scalar)) return false;
            Append(builder, (uint)scalar);
        }
        var text = builder.ToString();
        try
        {
            return string.Equals(text.Normalize(NormalizationForm.FormC), text, StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            // WebURL rejects the label anyway when any scalar is not valid
            // for a domain; otherwise the outcome cannot be proven.
            if (!label.TrueForAll(IsValidForDomain)) return false;
            throw new NotSupportedException("The system normalizer rejected an IDNA-valid label.");
        }
    }

    private static bool Validate(List<int> label, bool knownMappedAndNormalized, ref bool bidiDomain, ref bool bidiFailure)
    {
        if (!knownMappedAndNormalized)
        {
            if (!IsNfc(label)) return false;
            foreach (var scalar in label)
            {
                if (!IsValidForDomain(scalar)) return false;
            }
        }
        byte? previous = null;
        var rightToLeft = false;
        byte? beforeTrailingMarks = null;
        bool hasEN = false, hasAN = false;
        for (var index = 0; index < label.Count; index++)
        {
            var scalar = label[index];
            var info = Flags(scalar);
            if (index == 0 && IsMark(info)) return false;
            if (scalar is 0x200C or 0x200D)
            {
                if (previous is not { } before) return false;
                if (!IsVirama(before) && !(scalar == 0x200C && ZeroWidthNonJoinerContext(label, index))) return false;
            }
            var bidi = Bidi(info);
            if (!bidiDomain && bidi is BidiRorAL or BidiAN) bidiDomain = true;
            if (index == 0)
            {
                if (bidi == BidiL) rightToLeft = false;
                else if (bidi == BidiRorAL) rightToLeft = true;
                else bidiFailure = true;
            }
            else
            {
                if (bidi == BidiNSM)
                {
                    beforeTrailingMarks ??= previous;
                }
                else
                {
                    beforeTrailingMarks = null;
                }
                if (!rightToLeft)
                {
                    if (bidi is not (BidiL or BidiEN or BidiESorCSorETorONorBN or BidiNSM)) bidiFailure = true;
                }
                else
                {
                    switch (bidi)
                    {
                        case BidiRorAL or BidiESorCSorETorONorBN or BidiNSM: break;
                        case BidiAN: hasAN = true; break;
                        case BidiEN: hasEN = true; break;
                        default: bidiFailure = true; break;
                    }
                }
            }
            previous = info;
        }
        if ((beforeTrailingMarks ?? previous) is { } last)
        {
            var lastBidi = Bidi(last);
            if (!rightToLeft)
            {
                if (lastBidi is not (BidiL or BidiEN)) bidiFailure = true;
            }
            else if (lastBidi is not (BidiRorAL or BidiEN or BidiAN))
            {
                bidiFailure = true;
            }
        }
        if (rightToLeft && hasEN && hasAN) bidiFailure = true;
        return true;
    }

    /// <summary>The ZWNJ context rule: (L|D) T* ZWNJ T* (R|D).</summary>
    private static bool ZeroWidthNonJoinerContext(List<int> label, int joiner)
    {
        var cursor = joiner;
        var foundBefore = false;
        while (cursor > 0)
        {
            cursor--;
            var type = Joining(Flags(label[cursor]));
            if (type is JoinL or JoinD)
            {
                foundBefore = true;
                break;
            }
            if (type != JoinT) return false;
        }
        if (!foundBefore) return false;
        for (cursor = joiner + 1; cursor < label.Count; cursor++)
        {
            var type = Joining(Flags(label[cursor]));
            if (type is JoinR or JoinD) return true;
            if (type != JoinT) return false;
        }
        return false;
    }

    // MARK: - Punycode (WebURL Sources/IDNA/Punycode.swift)

    private const uint Base = 36, TMin = 1, TMax = 26, Skew = 38, Damp = 700, InitialBias = 72, InitialN = 0x80;

    private static uint AdaptBias(uint delta, uint processed, bool first)
    {
        unchecked
        {
            delta = first ? delta / Damp : delta / 2;
            delta += delta / processed;
            uint k = 0;
            while (delta > ((Base - TMin) * TMax) / 2)
            {
                delta /= Base - TMin;
                k += Base;
            }
            return k + (((Base - TMin + 1) * delta) / (delta + Skew));
        }
    }

    private static uint? DecodeDigit(int c) => c switch
    {
        >= 'a' and <= 'z' => (uint)(c - 'a'),
        >= '0' and <= '9' => (uint)(26 + c - '0'),
        >= 'A' and <= 'Z' => (uint)(c - 'A'),
        _ => null,
    };

    private static char EncodeDigit(uint number) => "abcdefghijklmnopqrstuvwxyz0123456789"[(int)Math.Min(number, 35)];

    /// <summary><c>Punycode.decodeInPlace</c>: true when the label had the
    /// <c>xn--</c> prefix and was decoded (its first <paramref name="count"/>
    /// scalars), false when it is not Punycode, null on failure.</summary>
    private static bool? PunycodeDecode(List<int> buffer, out int count)
    {
        count = buffer.Count;
        if (buffer.Count < 4 || buffer[0] != 'x' || buffer[1] != 'n' || buffer[2] != '-' || buffer[3] != '-')
        {
            return false;
        }
        var tail = 4;
        uint processed = 0;
        var delimiter = buffer.LastIndexOf('-');
        if (delimiter >= tail)
        {
            var destination = 0;
            for (var source = tail; source < delimiter; source++)
            {
                if (buffer[source] >= 0x80) return null;
                buffer[destination++] = buffer[source];
            }
            tail = delimiter + 1;
            processed = (uint)destination;
        }
        var insertion = 0;
        uint codePoint = InitialN, bias = InitialBias;
        unchecked
        {
            while (tail < buffer.Count)
            {
                uint delta = 0;
                uint weight = 1, k = Base;
                while (true)
                {
                    if (tail >= buffer.Count || DecodeDigit(buffer[tail]) is not { } digit) return null;
                    tail++;
                    if (digit > (uint.MaxValue - delta) / weight) return null;
                    delta += digit * weight;
                    var t = k <= bias ? TMin : Math.Min(k - bias, TMax);
                    if (digit < t) break;
                    var product = (ulong)weight * (Base - t);
                    if (product > uint.MaxValue) return null;
                    weight = (uint)product;
                    k += Base;
                }
                processed += 1;
                bias = AdaptBias(delta, processed, insertion == 0);
                var stepsToEnd = processed - (uint)insertion;
                if (delta < stepsToEnd)
                {
                    insertion += (int)delta;
                }
                else
                {
                    delta -= stepsToEnd;
                    var sum = (ulong)codePoint + 1 + delta / processed;
                    if (sum > uint.MaxValue) return null;
                    codePoint = (uint)sum;
                    insertion = (int)(delta % processed);
                }
                if (!Rune.IsValid(codePoint)) return null;
                // Shift [insertion, processed - 1) right by one; the slot at
                // processed - 1 was already consumed from the tail.
                for (var index = (int)processed - 1; index > insertion; index--)
                {
                    buffer[index] = buffer[index - 1];
                }
                buffer[insertion] = (int)codePoint;
                insertion++;
            }
        }
        count = (int)processed;
        return true;
    }

    /// <summary><c>Punycode.encode</c>: an empty or all-ASCII label is
    /// written unchanged.</summary>
    private static bool PunycodeEncode(List<int> source, StringBuilder output)
    {
        if (source.Count == 0 || source.TrueForAll(scalar => scalar < 0x80))
        {
            foreach (var scalar in source) output.Append((char)scalar);
            return true;
        }
        output.Append("xn--");
        uint basic = 0, all = 0;
        foreach (var scalar in source)
        {
            all++;
            if (scalar < 0x80)
            {
                output.Append((char)scalar);
                basic++;
            }
        }
        if (basic > 0) output.Append('-');
        if (all >= 0xF0F) return false;
        unchecked
        {
            uint delta = 0, processed = basic, codePoint = InitialN, bias = InitialBias;
            while (processed < all)
            {
                uint next = 0x10FFFF;
                foreach (var scalar in source)
                {
                    if ((uint)scalar >= codePoint && (uint)scalar < next) next = (uint)scalar;
                }
                delta += (next - codePoint) * (processed + 1);
                codePoint = next;
                foreach (var scalar in source)
                {
                    if ((uint)scalar < codePoint)
                    {
                        delta++;
                    }
                    else if ((uint)scalar == codePoint)
                    {
                        var q = delta;
                        for (var k = Base; ; k += Base)
                        {
                            var t = k <= bias ? TMin : Math.Min(k - bias, TMax);
                            if (q < t)
                            {
                                output.Append(EncodeDigit(q));
                                break;
                            }
                            output.Append(EncodeDigit(t + (q - t) % (Base - t)));
                            q = (q - t) / (Base - t);
                        }
                        bias = AdaptBias(delta, processed + 1, processed == basic);
                        delta = 0;
                        processed++;
                    }
                }
                delta++;
                codePoint++;
            }
        }
        return true;
    }
}
