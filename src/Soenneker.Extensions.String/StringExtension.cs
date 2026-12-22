using Soenneker.Extensions.Char;
using Soenneker.Extensions.Spans.Readonly.Chars;
using Soenneker.Utils.Random;
using System;
using System.Buffers;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Contracts;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Soenneker.Extensions.String;

/// <summary>
/// A collection of useful string extension methods
/// </summary>
public static partial class StringExtension
{
    /// <summary>
    /// Safe on modern hardware (Intel Core 6th gen+ / AMD Ryzen 1st gen+ / ARM Cortex-A72+).
    /// </summary>

    private const int _largeStackAllocThreshold = 512;

    // The complete char.IsWhiteSpace set; searched in one vectorized pass.
    private static readonly SearchValues<char> _whiteSpaceSearchValues =
        SearchValues.Create("\t\n\v\f\r \u0085\u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000");

    private static readonly SearchValues<char> _asciiWhiteSpaceSearchValues = SearchValues.Create(" \t\r\n\f\v");
    private static readonly SearchValues<char> _asciiAlphaNumericSearchValues = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789");
    private static readonly SearchValues<char> _normalizedSlugSearchValues = SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-_");
    private static readonly SearchValues<char> _slugLettersAndDigits = SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789");
    private static readonly SearchValues<string> _repeatedSlugSeparators = SearchValues.Create(["--", "-_", "_-", "__"], StringComparison.Ordinal);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int IndexOfWhiteSpaceFast(ReadOnlySpan<char> value)
    {
        if (value.Length >= 512 && Ascii.IsValid(value))
            return value.IndexOfAny(_asciiWhiteSpaceSearchValues);
        return value.IndexOfAny(_whiteSpaceSearchValues);
    }

    /// <summary>
    /// Truncates a string to the specified length.
    /// </summary>
    /// <param name="value">The string to truncate.</param>
    /// <param name="length">The maximum length of the truncated string.</param>
    /// <returns>The truncated string.</returns>
    public static string Truncate(this string value, int length)
    {
        if (value.IsNullOrEmpty())
            return "";

        // If the requested length >= the current length, just return the original (no new allocation).
        if (length >= value.Length)
            return value;

        if (length <= 0)
            return "";

        // Allocate a new string from the first 'length' characters.
        return value[..length];
    }

    /// <summary>
    /// Determines whether a string contains only alphanumeric characters.
    /// </summary>
    /// <param name="value">The string to check.</param>
    /// <returns>True if the string is alphanumeric, otherwise false.</returns>
    [Pure]
    public static bool IsAlphaNumeric(this string? value)
    {
        if (value.IsNullOrEmpty())
            return false;

        int first = value.AsSpan().IndexOfAnyExcept(_asciiAlphaNumericSearchValues);
        if (first < 0)
            return true;

        for (int i = first; i < value.Length; i++)
            if (!value[i].IsLetterOrDigitFast())
                return false;
        return true;
    }

    /// <summary>
    /// Removes all non-digit characters from the string.
    /// </summary>
    /// <param name="value">The input string.</param>
    /// <returns>A new string that contains only the digit characters from the original string.</returns>
    [Pure]
    [return: NotNullIfNotNull(nameof(value))]
    public static string? RemoveNonDigits(this string? value)
    {
        if (value.IsNullOrEmpty())
            return value;

        ReadOnlySpan<char> s = value.AsSpan();

        int firstNonDigit = s.IndexOfAnyExceptInRange('0', '9');
        if (firstNonDigit >= 0 && s[firstNonDigit].IsDigitFast())
        {
            // Non-ASCII decimal digits remain part of this API's contract.
            while (++firstNonDigit < s.Length && s[firstNonDigit].IsDigitFast()) { }
            if (firstNonDigit == s.Length)
                return value;
        }

        if (firstNonDigit < 0)
            return value;

        if (s.Length - firstNonDigit >= 128 && !s[(firstNonDigit + 1)..].ContainsAnyExceptInRange('0', '9'))
            return string.Concat(s[..firstNonDigit], s[(firstNonDigit + 1)..]);

        int outLen = firstNonDigit;
        for (int i = firstNonDigit + 1; i < s.Length; i++)
        {
            if (s[i]
                .IsDigitFast())
                outLen++;
        }

        if (outLen == 0)
            return string.Empty;

        return string.Create(outLen, (value, firstNonDigit), static (dst, state) =>
        {
            (string src, int firstBad) = state;
            ReadOnlySpan<char> sp = src.AsSpan();

            sp[..firstBad]
                .CopyTo(dst);
            int w = firstBad;

            for (int i = firstBad + 1; i < sp.Length; i++)
            {
                char c = sp[i];
                if (c.IsDigitFast())
                    dst[w++] = c;
            }
        });
    }

    /// <summary>
    /// Removes all white-space characters from the string.
    /// </summary>
    /// <param name="value">The input string.</param>
    /// <returns>A new string that contains only the non-white-space characters from the original string.</returns>
    [Pure]
    [return: NotNullIfNotNull(nameof(value))]
    public static string? RemoveWhiteSpace(this string? value)
    {
        if (value.IsNullOrEmpty())
            return value;

        ReadOnlySpan<char> s = value;

        int first = IndexOfWhiteSpaceFast(s);

        if (first < 0)
            return value;

        // In printable ASCII, space is the only whitespace character.
        if (s.Length - first >= 128)
        {
            if (s[first] == ' ' && !s[(first + 1)..].ContainsAnyExceptInRange(' ', '~'))
                return value.RemoveAllChar(' ');
            if (IndexOfWhiteSpaceFast(s[(first + 1)..]) < 0)
                return string.Concat(s[..first], s[(first + 1)..]);
        }

        int outLen = first;
        for (int i = first + 1; i < s.Length; i++)
            if (!s[i].IsWhiteSpaceFast())
                outLen++;

        if (outLen == 0)
            return string.Empty;

        return string.Create(outLen, (value, first), static (dst, st) =>
        {
            (string src, int start) = st;
            ReadOnlySpan<char> sp = src;

            sp[..start]
                .CopyTo(dst);
            int w = start;

            for (int i = start + 1; i < sp.Length; i++)
            {
                char c = sp[i];
                if (!c.IsWhiteSpaceFast())
                    dst[w++] = c;
            }
        });
    }

    /// <summary>
    /// Removes all occurrences of a specified character from the input string.
    /// </summary>
    /// <param name="value">The string to process. If <c>null</c> or empty, it is returned as-is.</param>
    /// <param name="removeChar">The character to remove from the string.</param>
    /// <returns>
    /// A new string with all instances of <paramref name="removeChar"/> removed,
    /// or the original string if no changes were necessary. Returns <c>null</c> if <paramref name="value"/> is <c>null</c>.
    /// </returns>
    /// <remarks>
    /// This method avoids unnecessary allocations by only creating a buffer if at least one character is removed.
    /// </remarks>
    [Pure]
    [return: NotNullIfNotNull(nameof(value))]
    public static string? RemoveAllChar(this string? value, char removeChar)
    {
        if (value.IsNullOrEmpty())
            return value;

        ReadOnlySpan<char> s = value;
        int first = s.IndexOf(removeChar);
        if (first < 0)
            return value;

        int outLen = s.Length - 1 - s[(first + 1)..].Count(removeChar);

        // Bulk copies pay off when at least 16 characters remain per match on average.
        if (s.Length - first >= 128 && s.Length - outLen <= (s.Length - first) / 16)
            return RemoveSparseCharacters(value, first, removeChar, outLen);

        if (outLen == 0)
            return string.Empty;

        return string.Create(outLen, (value, first, removeChar), static (dst, st) =>
        {
            (string src, int start, char rm) = st;
            ReadOnlySpan<char> sp = src;
            sp[..start]
                .CopyTo(dst);
            int w = start;
            for (int i = start + 1; i < sp.Length; i++)
            {
                char c = sp[i];
                if (c != rm)
                    dst[w++] = c;
            }
        });
    }

    private static string RemoveSparseCharacters(string value, int first, char removeChar, int length)
    {
        if (length == value.Length - 1)
            return string.Concat(value.AsSpan(0, first), value.AsSpan(first + 1));

        return string.Create(length, (value, first, removeChar), static (destination, state) =>
        {
            ReadOnlySpan<char> remaining = state.value;
            int next = state.first;
            do
            {
                remaining[..next].CopyTo(destination);
                destination = destination[next..];
                remaining = remaining[(next + 1)..];
                next = remaining.IndexOf(state.removeChar);
            } while (next >= 0);

            remaining.CopyTo(destination);
        });
    }

    /// <summary>
    /// Removes all white-space characters from the string.
    /// </summary>
    /// <param name="value">The input string.</param>
    /// <returns>A new string that contains only the non-white-space characters from the original string.</returns>
    [Pure, MethodImpl(MethodImplOptions.AggressiveInlining)]
    [return: NotNullIfNotNull(nameof(value))]
    public static string? RemoveDashes(this string? value)
    {
        return value.RemoveAllChar('-');
    }

    /// <summary>
    /// Determines whether the string ends with any of the specified suffixes.
    /// </summary>
    /// <param name="value">The string to check.</param>
    /// <param name="suffixes">An enumerable collection of suffixes to check against.</param>
    /// <param name="comparison">One of the enumeration values that specifies how the strings will be compared.</param>
    /// <returns><c>true</c> if the string ends with any of the specified suffixes; otherwise, <c>false</c>.</returns>
    [Pure]
    public static bool EndsWithAny(this string value, string[] suffixes, StringComparison comparison = StringComparison.Ordinal)
    {
        if (value.IsNullOrEmpty() || suffixes is null || suffixes.Length == 0)
            return false;

        for (var i = 0; i < suffixes.Length; i++)
        {
            string s = suffixes[i];
            if (!s.IsNullOrEmpty() && value.EndsWith(s, comparison))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Determines whether the string starts with any of the specified prefixes.
    /// </summary>
    /// <param name="value">The string to check.</param>
    /// <param name="prefixes">An enumerable collection of prefixes to check against.</param>
    /// <param name="comparison">One of the enumeration values that specifies how the strings will be compared.</param>
    /// <returns><c>true</c> if the string starts with any of the specified prefixes; otherwise, <c>false</c>.</returns>
    [Pure]
    public static bool StartsWithAny(this string value, string[] prefixes, StringComparison comparison = StringComparison.Ordinal)
    {
        if (value.IsNullOrEmpty() || prefixes is null || prefixes.Length == 0)
            return false;

        for (var i = 0; i < prefixes.Length; i++)
        {
            string p = prefixes[i];

            if (!p.IsNullOrEmpty() && value.StartsWith(p, comparison))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Determines whether the string contains any of the specified values.
    /// </summary>
    /// <param name="value">The string to check.</param>
    /// <param name="values">A list of values to search for.</param>
    /// <param name="comparison">One of the enumeration values that specifies how the strings will be compared.</param>
    /// <returns><c>true</c> if the string contains any of the specified values; otherwise, <c>false</c>.</returns>
    [Pure]
    public static bool ContainsAny(this string value, IList<string> values, StringComparison comparison = StringComparison.Ordinal)
    {
        if (values is null)
            return false;
        if (values is string[] array)
            return ContainsAnyCore(value, array, comparison);
        if (values.GetType() == typeof(List<string>))
            return ContainsAnyCore(value, CollectionsMarshal.AsSpan((List<string>)values), comparison);

        int count = values.Count;
        for (var i = 0; i < count; i++)
        {
            string needle = values[i];

            if (needle.HasContent() && value.IndexOf(needle, comparison) >= 0)
                return true;
        }

        return false;
    }

    private static bool ContainsAnyCore(string value, ReadOnlySpan<string> candidates, StringComparison comparison)
    {
        foreach (string candidate in candidates)
            if (candidate.HasContent() && value.IndexOf(candidate, comparison) >= 0)
                return true;
        return false;
    }

    /// <summary>
    /// Determines whether the string contains any of the specified characters.
    /// </summary>
    /// <param name="value">The string to check.</param>
    /// <param name="characters">The characters to search for.</param>
    /// <returns><c>true</c> if the string contains any of the specified characters; otherwise, <c>false</c>.</returns>
    [Pure]
    public static bool ContainsAny(this string value, params char[]? characters)
    {
        if (value.IsNullOrEmpty() || characters is null || characters.Length == 0)
            return false;

        // Fast SIMD path in the runtime
        return value.AsSpan()
                    .IndexOfAny(characters) >= 0;
    }

    /// <summary>
    /// Determines whether the string contains at least one requested character.
    /// </summary>
    /// <param name="value">The string to inspect or convert.</param>
    /// <param name="searchValues">The optimized character set to search for.</param>
    /// <returns>True when any requested character occurs.</returns>
    [Pure]
    public static bool ContainsAny(this string value, SearchValues<char> searchValues)
    {
        if (value.IsNullOrEmpty())
            return false;

        return value.AsSpan()
                    .IndexOfAny(searchValues) >= 0;
    }

    /// <summary>
    /// Determines whether the string contains at least one requested character.
    /// </summary>
    /// <param name="value">The string to search.</param>
    /// <param name="characters">The candidate characters to search for.</param>
    /// <returns>True when any requested character occurs.</returns>
    [Pure]
    public static bool ContainsAny(this string value, ReadOnlySpan<char> characters)
    {
        if (value.IsNullOrEmpty() || characters.Length == 0)
            return false;

        return value.AsSpan()
                    .IndexOfAny(characters) >= 0;
    }

    /// <summary>
    /// Determines whether the string is equal to any of the specified strings using the specified comparison rules.
    /// </summary>
    /// <param name="value">The string to check.</param>
    /// <param name="comparison">One of the enumeration values that specifies how the strings will be compared.</param>
    /// <param name="strings">The strings to compare against.</param>
    /// <returns><c>true</c> if the string is equal to any of the specified strings; otherwise, <c>false</c>.</returns>
    [Pure]
    public static bool EqualsAny(this string value, StringComparison comparison = StringComparison.Ordinal, params string[] strings)
    {
        if (strings is null || strings.Length == 0)
            return false;

        ReadOnlySpan<char> needle = value;

        for (var i = 0; i < strings.Length; i++)
        {
            if (needle.Equals(strings[i]
                    .AsSpan(), comparison))
                return true;
        }

        return false;
    }


    /// <summary>
    /// Determines whether the string is equal to any of the strings in the specified collection using the specified comparison rules.
    /// </summary>
    /// <param name="value">The string to check.</param>
    /// <param name="strings">The collection of strings to compare against.</param>
    /// <param name="comparison">One of the enumeration values that specifies how the strings will be compared.</param>
    /// <returns><c>true</c> if the string is equal to any of the strings in the collection; otherwise, <c>false</c>.</returns>
    [Pure]
    public static bool EqualsAny(this string value, IEnumerable<string> strings, StringComparison comparison = StringComparison.Ordinal)
    {
        // If the collection is null, there's nothing to compare.
        if (strings is null)
            return false;

        if (strings is string[] array)
            return EqualsAnyCore(value, array, comparison);
        if (strings.GetType() == typeof(List<string>))
            return EqualsAnyCore(value, CollectionsMarshal.AsSpan((List<string>)strings), comparison);

        foreach (string candidate in strings)
        {
            if (string.Equals(value, candidate, comparison))
                return true;
        }

        return false;
    }

    private static bool EqualsAnyCore(string value, ReadOnlySpan<string> candidates, StringComparison comparison)
    {
        foreach (string candidate in candidates)
            if (string.Equals(value, candidate, comparison))
                return true;

        return false;
    }

    /// <summary>
    /// From Date, with "dd/MM/yyyy" (assuming local)       
    /// </summary>
    /// <returns>From Date, with "dd/MM/yyyy" (assuming local).</returns>
    [Pure, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DateTime? ToDateTime(this string? date) =>
        DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTime dt) ? dt : null;

    /// <summary>
    /// Parses a string with invariant culture and adjusts the result to UTC; invalid input produces null.
    /// </summary>
    /// <param name="value">The date and time text to parse.</param>
    /// <returns>The parsed UTC-adjusted value, or null when parsing fails.</returns>
    [Pure, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DateTime? ToUtcDateTime(this string? value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out DateTime dt) ? dt : null;

    /// <summary>
    /// Parses a string into a DateTimeOffset using invariant culture.
    /// If the input has no offset/zone, it is assumed to be local.
    /// </summary>
    /// <returns>Parses a string into a DateTimeOffset using invariant culture. If the input has no offset/zone, it is assumed to be local.</returns>
    [Pure, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DateTimeOffset? ToDateTimeOffset(this string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto) ? dto : null;

    /// <summary>
    /// Parses a string into a DateTimeOffset using invariant culture, then normalizes it to UTC (offset 00:00).
    /// If the input has no offset/zone, it is assumed to be local before conversion to UTC.
    /// </summary>
    /// <returns>Parses a string into a DateTimeOffset using invariant culture, then normalizes it to UTC (offset 00:00). If the input has no offset/zone, it is assumed to be local before conversion to UTC.</returns>
    [Pure, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DateTimeOffset? ToUtcDateTimeOffset(this string? value)
    {
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var dto))
            return null;

        // Ensure Offset == 00:00 (Normalize)
        return dto.ToUniversalTime();
    }

    private static readonly string[] _isoDateTimeOffsetFormats =
    [
        "O", // 2024-10-03T13:40:34.5299422Z or +00:00
        "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"
    ];

    /// <summary>
    /// Strict ISO-8601 parse (recommended for APIs). Handles "Z" and explicit offsets reliably.
    /// If no offset is present, it will assume local.
    /// </summary>
    /// <returns>Strict ISO-8601 parse (recommended for APIs). Handles "Z" and explicit offsets reliably. If no offset is present, it will assume local.</returns>
    [Pure, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DateTimeOffset? ToIsoDateTimeOffset(this string? value)
    {
        if (value.IsNullOrEmpty())
            return null;

        return DateTimeOffset.TryParseExact(value, _isoDateTimeOffsetFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTimeOffset dto)
            ? dto
            : null;
    }

    /// <summary>
    /// Strict ISO-8601 parse, normalized to UTC (offset 00:00).
    /// If no offset is present, assumes local before conversion to UTC.
    /// </summary>
    /// <returns>Strict ISO-8601 parse, normalized to UTC (offset 00:00). If no offset is present, assumes local before conversion to UTC.</returns>
    [Pure, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DateTimeOffset? ToUtcIsoDateTimeOffset(this string? value)
    {
        var dto = value.ToIsoDateTimeOffset();
        return dto?.ToUniversalTime();
    }


    /// <summary>
    /// Replaces periods with dashes
    /// </summary>
    /// <returns>Replaces periods with dashes.</returns>
    [Pure]
    public static string ToDashesFromPeriods(this string value)
    {
        return value.Replace('.', '-');
    }

    /// <summary>
    /// Replaces whitespace with dashes
    /// </summary>
    /// <returns>Replaces whitespace with dashes.</returns>
    [Pure]
    public static string ToDashesFromWhiteSpace(this string value)
    {
        ReadOnlySpan<char> s = value.AsSpan();
        int first = IndexOfWhiteSpaceFast(s);

        if (first < 0)
            return value; // return original ref

        if (s.Length - first >= 128)
        {
            if (s[first] == ' ' && !s[(first + 1)..].ContainsAnyExceptInRange(' ', '~'))
                return value.Replace(' ', '-');
            if (IndexOfWhiteSpaceFast(s[(first + 1)..]) < 0)
                return string.Concat(s[..first], "-", s[(first + 1)..]);
        }

        return string.Create(value.Length, (value, first), static (Span<char> dst, (string src, int start) st) =>
        {
            (string src, int start) = st;
            src.AsSpan(0, start)
               .CopyTo(dst);

            ReadOnlySpan<char> ss = src.AsSpan();

            for (int i = start; i < ss.Length; i++)
            {
                dst[i] = ss[i]
                    .IsWhiteSpaceFast()
                    ? '-'
                    : ss[i];
            }
        });
    }

    /// <summary>
    /// Converts a comma-separated string into a list of trimmed, non-empty substrings.
    /// </summary>
    /// <remarks>Empty entries and whitespace-only substrings are ignored in the resulting list.</remarks>
    /// <param name="value">The comma-separated string to parse. Can be null.</param>
    /// <returns>A list of trimmed, non-empty substrings parsed from the input. Returns an empty list if the input is null or
    /// contains no non-empty values.</returns>
    [Pure]
    public static List<string> FromCommaSeparatedToList(this string? value)
    {
        if (value.IsNullOrEmpty())
            return [];

        int firstComma = value.IndexOf(',');
        if (firstComma < 0)
        {
            string item = value.Trim();
            return item.Length == 0 ? [] : [item];
        }

        ReadOnlySpan<char> remaining = value;
        ReadOnlySpan<char> tail = remaining[(firstComma + 1)..];
        int capacity = tail.Count(',') + 2;

        // Avoid sizing the backing array by separator count when fields are sparse.
        if (capacity >= 32 && (firstComma == 0 || capacity > (value.Length >> 1) + 1 || tail.TrimStart().StartsWith(",")))
            return SplitSparseFields(value);

        if (capacity > 1024 && (capacity > value.Length / 2 || value.Contains(",,", StringComparison.Ordinal) ||
                                value.Contains(", ,", StringComparison.Ordinal) || value.Contains(",\t,", StringComparison.Ordinal)))
            return SplitSparseFields(value);

        var list = new List<string>(capacity);
        string previous = string.Empty;
        int separator = firstComma;
        while (true)
        {
            ReadOnlySpan<char> item = (separator < 0 ? remaining : remaining[..separator]).Trim();
            if (!item.IsEmpty)
            {
                previous = MaterializeField(item, previous);
                list.Add(previous);
            }

            if (separator < 0)
                break;

            remaining = remaining[(separator + 1)..];
            separator = remaining.IndexOf(',');
        }

        return list;
    }

    private static List<string> SplitSparseFields(ReadOnlySpan<char> value)
    {
        // Count actual fields before allocating the backing array. Skip whole runs
        // of separators and common padding on both passes.
        ReadOnlySpan<char> remaining = value;
        int count = 0;
        while (TryReadField(ref remaining, out _))
            count++;

        var fields = new List<string>(count);
        string previous = string.Empty;
        remaining = value;
        while (TryReadField(ref remaining, out ReadOnlySpan<char> field))
        {
            previous = MaterializeField(field, previous);
            fields.Add(previous);
        }

        return fields;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadField(ref ReadOnlySpan<char> remaining, out ReadOnlySpan<char> field)
    {
        while (!remaining.IsEmpty)
        {
            if (remaining[0] is ',' or ' ' or '\t')
            {
                int start = remaining.IndexOfAnyExcept(',', ' ', '\t');
                if (start < 0)
                    break;
                remaining = remaining[start..];
            }

            int end = remaining.IndexOf(',');
            field = (end < 0 ? remaining : remaining[..end]).Trim();
            remaining = end < 0 ? default : remaining[(end + 1)..];
            if (!field.IsEmpty)
                return true;
        }

        field = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string MaterializeField(ReadOnlySpan<char> field, string previous)
    {
        if (field.IsEmpty)
            return string.Empty;

        // Reuse the runtime's cached decimal strings for individual ASCII digits.
        if (field.Length == 1 && char.IsAsciiDigit(field[0]))
            return ((uint)(field[0] - '0')).ToString(CultureInfo.InvariantCulture);

        // A differing suffix rules out repeated fields without rescanning a shared prefix.
        if (field.Length == previous.Length && field[^1] == previous[^1] && field.SequenceEqual(previous))
            return previous;

        return field.ToString();
    }

    /// <summary>
    /// Splits the specified string into an array of non-empty, trimmed substrings based on the given delimiter.
    /// </summary>
    /// <param name="value">The string to split. Can be null or contain only whitespace.</param>
    /// <param name="delimiter">The character to use as the delimiter for splitting the string.</param>
    /// <returns>An array of non-empty, trimmed substrings, or null if the input is null, contains only whitespace, or no
    /// non-empty substrings are found.</returns>
    [Pure]
    public static string[]? SplitTrimmedNonEmpty(this string? value, char delimiter)
    {
        if (value.IsNullOrEmpty())
            return null;

        if (!value.Contains(delimiter))
        {
            string item = value.Trim();
            return item.Length == 0 ? null : [item];
        }

        string[] result = value.AsSpan().SplitTrimmedNonEmpty(delimiter);
        return result.Length == 0 ? null : result;
    }

    /// <summary>
    /// Equivalent to Encoding.UTF8.GetBytes(value)
    /// </summary>
    /// <returns>A value equivalent to Encoding.UTF8.GetBytes(value).</returns>
    [Pure]
    public static byte[] ToBytes(this string str)
    {
        if (str.IsNullOrEmpty())
            return [];

        return Encoding.UTF8.GetBytes(str);
    }

    /// <summary>
    /// Decodes Base64 text to bytes; null or empty text produces an empty array.
    /// </summary>
    /// <param name="value">The Base64 text to decode.</param>
    /// <returns>The decoded bytes.</returns>
    [Pure, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte[] ToBytesFromBase64(this string value)
    {
        // Handle null or empty up front.
        if (value.IsNullOrEmpty())
            return [];

        return Convert.FromBase64String(value);
    }

    /// <summary>
    /// Decodes hexadecimal text to bytes; null or empty text produces an empty array.
    /// </summary>
    /// <param name="hex">The hexadecimal text to decode.</param>
    /// <returns>The decoded bytes.</returns>
    [Pure, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte[] ToBytesFromHex(this string hex)
    {
        if (hex.IsNullOrEmpty())
            return [];

        return Convert.FromHexString(hex);
    }

    /// <summary>
    /// Replaces "\r\n" with "\n"
    /// </summary>
    /// <returns>Replaces "\r\n" with "\n".</returns>
    [Pure]
    public static string ToUnixLineBreaks(this string value)
    {
        int first = value.IndexOf('\r');
        if (first < 0)
            return value;

        if (first + 1 < value.Length && value[first + 1] == '\n' && !value.AsSpan(first + 2).Contains('\r'))
            return value.Remove(first, 1);

        return value.Replace("\r\n", "\n");
    }

    /// <summary>
    /// Extracts the short form of a zip code by removing any characters after the hyphen (if present).
    /// </summary>
    /// <param name="value">The input zip code string.</param>
    /// <returns>The short form of the zip code.</returns>
    [Pure, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string ToShortZipCode(this string value)
    {
        int index = value.IndexOf('-');
        return index == -1 ? value : new string(value.AsSpan()[..index]);
    }

    /// <summary>
    /// Shuffles the characters in the string randomly.
    /// </summary>
    /// <param name="value">The input string to be shuffled.</param>
    /// <returns>The shuffled string.</returns>
    [Pure]
    public static string Shuffle(this string value)
    {
        if (value.IsNullOrEmpty() || value.Length == 1)
            return value;

        return string.Create(value.Length, value, static (destination, source) =>
        {
            source.AsSpan().CopyTo(destination);
            PerformShuffle(destination);
        });
    }

    private static void PerformShuffle(Span<char> buffer)
    {
        int n = buffer.Length;

        // Fisher-Yates Shuffle
        while (n > 1)
        {
            n--;
            int k = RandomUtil.Next(n + 1);

            // Swap elements
            (buffer[n], buffer[k]) = (buffer[k], buffer[n]);
        }
    }

    /// <summary>
    /// Securely shuffles the characters in the specified string.
    /// </summary>
    /// <param name="value">The string to shuffle.</param>
    /// <returns>A new string with the characters shuffled.</returns>
    [Pure]
    public static string SecureShuffle(this string value)
    {
        if (value.IsNullOrEmpty() || value.Length == 1)
            return value;

        return string.Create(value.Length, value, static (destination, source) =>
        {
            source.AsSpan().CopyTo(destination);
            PerformSecureShuffle(destination);
        });
    }

    private static void PerformSecureShuffle(Span<char> buffer)
    {
        int n = buffer.Length;

        // Fisher-Yates Shuffle with a cryptographically secure RNG
        while (n > 1)
        {
            n--;
            int k = RandomNumberGenerator.GetInt32(n + 1);

            // Swap elements
            (buffer[n], buffer[k]) = (buffer[k], buffer[n]);
        }
    }

    /// <summary>
    /// Shorthand for <see cref="string.IsNullOrEmpty"/>
    /// </summary>
    /// <returns><see langword="true"/> when the value is null or empty; otherwise <see langword="false"/>.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsNullOrEmpty([NotNullWhen(false)] this string? value)
    {
        // Perform a null check first, then check Length for efficiency
        // and to ensure minimal instruction execution in the common case.
        return value is null || value.Length == 0;
    }

    /// <summary>
    /// Determines whether a non-null string contains zero characters.
    /// </summary>
    /// <returns><see langword="true"/> for an empty string; <see langword="false"/> for null or non-empty text.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsEmpty(this string? value)
    {
        return value?.Length == 0;
    }

    /// <summary>
    /// Shorthand for <code>string.IsNullOrEmpty() == false</code>
    /// </summary>
    /// <remarks>This should be used over the IsPopulated() method on the IEnumerable extension</remarks>
    /// <returns><see langword="true"/> when the value is neither null nor empty; otherwise <see langword="false"/>.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasContent([NotNullWhen(true)] this string? value)
    {
        return !value.IsNullOrEmpty();
    }

    /// <summary>
    /// Shorthand for <see cref="string.IsNullOrWhiteSpace"/>
    /// </summary>
    /// <returns><see langword="true"/> when the value is null, empty, or whitespace-only; otherwise <see langword="false"/>.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsNullOrWhiteSpace([NotNullWhen(false)] this string? value) =>
        string.IsNullOrWhiteSpace(value);

    /// <summary>
    /// Determines whether every character is whitespace; null and empty strings are considered whitespace.
    /// </summary>
    /// <param name="value">The string to inspect.</param>
    /// <returns>True when the value contains no non-whitespace characters.</returns>
    [Pure]
    public static bool IsWhiteSpace([NotNullWhen(false)] this string? value)
    {
        return string.IsNullOrWhiteSpace(value);
    }

    /// <summary>
    /// Removes the trailing character from the specified string, if it exists.
    /// </summary>
    /// <param name="value">The string to remove the trailing character from.</param>
    /// <param name="charToRemove">The character to remove from the end of the string.</param>
    /// <returns>The string with the trailing character removed, or the original string if it is null or empty.</returns>
    [Pure]
    [return: NotNullIfNotNull(nameof(value))]
    public static string? RemoveTrailingChar(this string? value, char charToRemove)
    {
        if (value.IsNullOrEmpty())
            return value;

        if (value[^1] == charToRemove)
        {
            return value[..^1]; // Use string slicing for better readability and performance
        }

        return value;
    }

    /// <summary>
    /// Removes the leading character from the specified string, if it exists.
    /// </summary>
    /// <param name="value">The string to remove the leading character from.</param>
    /// <param name="charToRemove">The character to remove from the beginning of the string.</param>
    /// <returns>The string with the leading character removed, or the original string if it is null or empty.</returns>
    [Pure]
    [return: NotNullIfNotNull(nameof(value))]
    public static string? RemoveLeadingChar(this string? value, char charToRemove)
    {
        if (value.IsNullOrEmpty())
            return value;

        if (value[0] == charToRemove)
        {
            return value[1..]; // Use string slicing for better performance and readability
        }

        return value;
    }

    /// <summary>
    /// Converts to lowercase, and then removes/replaces characters that are invalid for URIs (does not replace accents right now)
    /// </summary>
    /// <returns>Converts to lowercase, and then removes/replaces characters that are invalid for URIs (does not replace accents right now).</returns>
    [Pure]
    [return: NotNullIfNotNull(nameof(value))]
    public static string? Slugify(this string? value)
    {
        if (value.IsNullOrEmpty())
            return value;

        ReadOnlySpan<char> source = value;
        if (source.Length >= 128)
        {
            if (!source.ContainsAnyExcept(_asciiAlphaNumericSearchValues))
                return value.ToLowerOrdinal();
            if (IsNormalizedSlug(source))
                return value;
        }

        char[]? rented = null;
        Span<char> destination = source.Length <= _largeStackAllocThreshold
            ? stackalloc char[source.Length]
            : (rented = ArrayPool<char>.Shared.Rent(source.Length));
        try
        {
            int written = WriteSlug(source, destination);
            if (written == source.Length && destination[..written].SequenceEqual(source))
                return value;
            return new string(destination[..written]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented);
        }
    }

    private static int WriteSlug(ReadOnlySpan<char> source, Span<char> destination)
    {
        int written = 0;
        int start = 0;
        int end = source.Length;
        if (source.Length >= 128)
        {
            int prefix = source.IndexOfAnyExcept(_slugLettersAndDigits);
            if (prefix >= 16)
            {
                source[..prefix].CopyTo(destination);
                start = written = prefix;
            }
            int last = source[start..].LastIndexOfAnyExcept(_slugLettersAndDigits);
            int tailStart = start + last + 1;
            if (source.Length - tailStart >= 128)
                end = tailStart;
        }

        // 0: no separator, 1: underscores only, 2: dash or whitespace.
        int separator = 0;
        for (int i = start; i < end; i++)
        {
            char original = source[i];
            char c = original.ToLowerInvariant();
            if (c <= 127)
            {
                if ((uint)(c - 'a') <= 25 || (uint)(c - '0') <= 9)
                {
                    if (separator != 0)
                    {
                        if (written != 0)
                            destination[written++] = separator == 1 ? '_' : '-';
                        separator = 0;
                    }

                    destination[written++] = c;
                }
                else if (c == '_')
                {
                    if (separator == 0)
                        separator = 1;
                }
                else if (c == '-' || c.IsWhiteSpaceFast())
                {
                    separator = 2;
                }
            }
            else if (char.IsLetterOrDigit(original))
            {
                if (separator != 0)
                {
                    if (written != 0)
                        destination[written++] = separator == 1 ? '_' : '-';
                    separator = 0;
                }
                destination[written++] = c;
            }
            else if (original.IsWhiteSpaceFast())
            {
                separator = 2;
            }
        }

        if (end < source.Length)
        {
            if (separator != 0 && written != 0)
                destination[written++] = separator == 1 ? '_' : '-';
            source[end..].CopyTo(destination[written..]);
            written += source.Length - end;
        }
        return written;
    }

    private static bool IsNormalizedSlug(ReadOnlySpan<char> value)
    {
        if (value.Length >= 32)
        {
            int first = value.IndexOfAnyExcept(_normalizedSlugSearchValues);
            if (first >= 0 && value[first] <= 127)
                return false;

            if (first < 0)
            {
                if (value[0] is '-' or '_' || value[^1] is '-' or '_')
                    return false;
                return !value.ContainsAny(_repeatedSlugSeparators);
            }
        }

        bool previousSeparator = true;
        foreach (char c in value)
        {
            if (c is '-' or '_')
            {
                if (previousSeparator)
                    return false;
                previousSeparator = true;
            }
            else
            {
                if (!c.IsLetterOrDigitFast() || c.ToLowerInvariant() != c)
                    return false;
                previousSeparator = false;
            }
        }

        return !previousSeparator;
    }


    /// <summary>
    /// Ignores the case of the string being passed in. 
    /// </summary>
    /// <exception cref="ArgumentException">If parsing fails</exception>
    /// <returns>Ignores the case of the string being passed in.</returns>
    [Pure]
    public static TEnum ToEnum<TEnum>(this string value) where TEnum : struct, Enum
    {
        if (value.IsNullOrEmpty())
            throw new ArgumentException($"Empty/null string was attempted to convert to enum of type {typeof(TEnum)}", nameof(value));

        return Enum.Parse<TEnum>(value, true);
    }

    /// <summary>
    /// Parses an enum name or numeric value without regard to case; null, empty, or invalid input produces null.
    /// </summary>
    /// <typeparam name="TEnum">The enum type to parse.</typeparam>
    /// <param name="value">Receives the parsed value when conversion succeeds.</param>
    /// <returns>The parsed enum value, or null when parsing fails.</returns>
    [Pure]
    public static TEnum? TryToEnum<TEnum>(this string? value) where TEnum : struct, Enum
    {
        if (value.IsNullOrEmpty())
            return null;

        bool parsedSuccessfully = Enum.TryParse(value, true, out TEnum rtn);

        if (parsedSuccessfully)
            return rtn;

        return null;
    }

    /// <summary>
    /// Builds a MemoryStream from a string.
    /// </summary>
    /// <remarks>Preferably you should be using Soenneker.Utils.MemoryStreamUtil!</remarks>
    /// <returns>Builds a MemoryStream from a string.</returns>
    [Pure]
    public static MemoryStream ToMemoryStream(this string str)
    {
        // Short-circuit for null/empty to avoid unnecessary allocations.
        if (str.IsNullOrEmpty())
            return new MemoryStream([]);

        byte[] buffer = Encoding.UTF8.GetBytes(str);

        // Wrap the buffer in a read-only MemoryStream.
        // The 'publiclyVisible' parameter (last bool) allows direct array access via GetBuffer(); 
        return new MemoryStream(buffer, 0, buffer.Length);
    }

    /// <summary>
    /// Takes a Base64 encoded string, converts it to a byte array, and then converts it to a UTF8 string.
    /// </summary>
    /// <remarks>Equivalent to <code>Convert.FromBase64String(str).ToStr()</code></remarks>
    /// <returns>Takes a Base64 encoded string, converts it to a byte array, and then converts it to a UTF8 string.</returns>
    [Pure]
    public static string ToStringFromBase64(this string s)
    {
        if (s.IsNullOrEmpty())
            return string.Empty;

        ReadOnlySpan<char> input = s.AsSpan();

        char[]? rentedChars = null;
        byte[]? rentedBytes = null;
        int maxBytes = (input.Length / 4 + (input.Length % 4 == 0 ? 0 : 1)) * 3;
        Span<byte> bytes = maxBytes <= _largeStackAllocThreshold
            ? stackalloc byte[maxBytes]
            : (rentedBytes = ArrayPool<byte>.Shared.Rent(maxBytes)).AsSpan(0, maxBytes);

        try
        {
            // Avoid scanning and copying ordinary Base64. This also lets the runtime
            // handle permitted whitespace without it affecting padding calculations.
            bool shortBase64Url = input.Length <= 64 && input.IndexOfAny('-', '_') >= 0;
            if (!shortBase64Url && Convert.TryFromBase64Chars(input, bytes, out int standardWritten))
                return Encoding.UTF8.GetString(bytes[..standardWritten]);

            int pad = input.Length & 3;
            if (pad == 1)
                throw new FormatException("Invalid Base64URL length.");

            // Decode ordinary unpadded Base64URL directly. Keep the normalization
            // fallback for mixed alphabets, padding, and legacy whitespace behavior.
            if (input.IndexOfAny('=', ' ', '\t') < 0 && input.IndexOfAny('\r', '\n') < 0 &&
                Base64Url.DecodeFromChars(input, bytes, out _, out int urlWritten) == OperationStatus.Done)
                return Encoding.UTF8.GetString(bytes[..urlWritten]);

            int extraPad = pad == 0 ? 0 : 4 - pad;
            int outCharsLen = input.Length + extraPad;

            Span<char> chars = outCharsLen <= _largeStackAllocThreshold
                ? stackalloc char[outCharsLen]
                : (rentedChars = ArrayPool<char>.Shared.Rent(outCharsLen)).AsSpan(0, outCharsLen);

            for (var i = 0; i < input.Length; i++)
            {
                char c = input[i];
                chars[i] = c == '-' ? '+' : c == '_' ? '/' : c;
            }

            for (var i = 0; i < extraPad; i++)
                chars[input.Length + i] = '=';

            if (!Convert.TryFromBase64Chars(chars, bytes, out int written))
                throw new FormatException("Invalid Base64 data.");

            return Encoding.UTF8.GetString(bytes[..written]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);

            if (rentedBytes is not null)
                ArrayPool<byte>.Shared.Return(rentedBytes, clearArray: false);

            if (rentedChars is not null)
            {
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(rentedChars.AsSpan()));
                ArrayPool<char>.Shared.Return(rentedChars, clearArray: false);
            }
        }
    }

    /// <summary>
    /// Takes a UTF8 string, converts it to a byte array using UTF8 encoding, and then converts that byte array to a Base64 encoded string.
    /// </summary>
    /// <param name="str"></param>
    /// <returns></returns>
    [Pure]
    public static string ToBase64(this string str)
    {
        if (str.IsNullOrEmpty())
            return string.Empty;

        ReadOnlySpan<char> chars = str;
        // One UTF-16 code unit needs at most three UTF-8 bytes, including replacement fallback.
        int capacity = chars.Length <= 64 ? chars.Length * 3 : Encoding.UTF8.GetByteCount(chars);

        byte[]? rented = null;
        Span<byte> utf8 = capacity <= _largeStackAllocThreshold ? stackalloc byte[capacity] : (rented = ArrayPool<byte>.Shared.Rent(capacity));
        int utf8Len = capacity;

        try
        {
            utf8Len = Encoding.UTF8.GetBytes(chars, utf8);
            return Convert.ToBase64String(utf8[..utf8Len]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(utf8[..utf8Len]);

            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: false);
        }
    }

    /// <summary>
    /// Essentially wraps string.Split(':').
    /// </summary>
    /// <remarks>Don't use this for splitting into document/partition keys, use <see cref="ToSplitId"/> instead.</remarks>
    /// <returns>Essentially wraps string.Split(':').</returns>
    [Pure]
    public static List<string>? ToIds(this string? value)
    {
        if (value.IsNullOrEmpty())
            return null;

        ReadOnlySpan<char> s = value.AsSpan();
        int separator = s.IndexOf(':');
        if (separator < 0)
            return [value];

        ReadOnlySpan<char> remaining = s[(separator + 1)..];
        int partCount = remaining.Count(':') + 2;
        if (partCount == 2)
        {
            string first = value[..separator];
            string second = remaining.Length == separator && remaining.SequenceEqual(first) ? first : value[(separator + 1)..];
            return [first, second];
        }

        var list = new List<string>(partCount);
        CollectionsMarshal.SetCount(list, partCount);
        Span<string> parts = CollectionsMarshal.AsSpan(list);
        string previous = MaterializeField(s[..separator], string.Empty);
        parts[0] = previous;
        for (int i = 1; i < partCount - 1; i++)
        {
            separator = remaining.IndexOf(':');
            previous = MaterializeField(remaining[..separator], previous);
            parts[i] = previous;
            remaining = remaining[(separator + 1)..];
        }

        parts[^1] = MaterializeField(remaining, previous);
        return list;
    }

    /// <summary>Returns slice ranges for partition/document without allocating.</summary>
    /// <returns>Slice ranges for partition/document without allocating.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (Range Partition, Range Document) ToSplitIdRanges(this string id)
    {
        id.ThrowIfNullOrEmpty();

        int i = id.LastIndexOf(':');
        if (i < 0)
            return (0..id.Length, 0..id.Length); // no colon

        return (0..i, (i + 1)..id.Length); // "pk:doc"
    }

    /// <summary>
    /// Entity ids are the concatenation of an entity's partitionKey and documentId.
    /// If an entity's partitionKey and documentId are the same, both return values will be equivalent to documentId. <para/>
    /// Format: {partitionKey}:{documentId} <para/>
    /// This also supports 'combined ids'. For example, a partition key could be guid1:guid2, and the document id is guid3. It would return guid1:guid2:guid3.
    /// </summary>
    /// <param name="id">id with 1 or 2 terms delimited by ':'.</param>
    /// <exception cref="ArgumentNullException">id cannot be null</exception>
    /// <returns>partition key, document id</returns>
    /// <summary>Existing API, materializes strings only when needed.</summary>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (string PartitionKey, string DocumentId) ToSplitId(this string id)
    {
        id.ThrowIfNullOrEmpty();
        int separator = id.LastIndexOf(':');
        return separator < 0 ? (id, id) : (id[..separator], id[(separator + 1)..]);
    }

    /// <summary>
    /// Concatenates the partition key and document ID with a colon separator using a stack-allocated buffer for optimized performance.
    /// </summary>
    /// <param name="documentId">The document ID to concatenate. Cannot be null.</param>
    /// <param name="partitionKey">The partition key to concatenate. Cannot be null.</param>
    /// <returns>A concatenated string in the format "partitionKey:documentId" using stack allocation to minimize memory usage and improve performance.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string AddPartitionKey(this string documentId, string partitionKey)
    {
        return string.Concat(partitionKey, ":", documentId);
    }

    /// <summary>
    /// Concatenates the partition key and document ID with a colon separator using a stack-allocated buffer for optimized performance.
    /// </summary>
    /// <param name="partitionKey">The partition key to concatenate. Cannot be null.</param>
    /// <param name="documentId">The document ID to concatenate. Cannot be null.</param>
    /// <returns>A concatenated string in the format "partitionKey:documentId" using stack allocation to minimize memory usage and improve performance.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string AddDocumentId(this string partitionKey, string documentId)
    {
        return string.Concat(partitionKey, ":", documentId);
    }

    /// <summary>
    /// Converts a string to a boolean value. Accepts "true", "false", "1", "0" (case-insensitive).
    /// Returns false if input is null, empty, or unrecognized.
    /// </summary>
    /// <returns>Converts a string to a boolean value. Accepts "true", "false", "1", "0" (case-insensitive). Returns false if input is null, empty, or unrecognized.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool ToBool(this string? value)
    {
        if (value is null)
            return false;

        ReadOnlySpan<char> s = value.AsSpan();

        if (s.Length == 1)
            return s[0] == '1';

        if (s.Length == 4)
        {
            return (s[0] | 0x20) == 't' &&
                   (s[1] | 0x20) == 'r' &&
                   (s[2] | 0x20) == 'u' &&
                   (s[3] | 0x20) == 'e';
        }

        return s.Length > 4 && (char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1])) && bool.TryParse(s, out bool result) && result;
    }

    /// <summary>
    /// Throws an <see cref="ArgumentException"/> if the input string is null or empty.
    /// </summary>
    /// <param name="input">The input string.</param>
    /// <param name="name">The name of the calling member.</param>
    /// <exception cref="ArgumentNullException">Thrown when the input string is null</exception>
    /// <exception cref="ArgumentException">Thrown when the input string is empty.</exception>
    public static void ThrowIfNullOrEmpty(this string? input, [CallerMemberName] string? name = null)
    {
        if (input.IsNullOrEmpty())
            throw input is null ? new ArgumentNullException(name, "String cannot be null") : new ArgumentException("String cannot be empty", name);
    }

    /// <summary>
    /// Throws an <see cref="ArgumentException"/> if the input string is null or whitespace.
    /// </summary>
    /// <param name="input">The input string.</param>
    /// <param name="name">The name of the calling member.</param>
    /// <exception cref="ArgumentNullException">Thrown when the input string is null</exception>
    /// <exception cref="ArgumentException">Thrown when the input string is empty or whitespace.</exception>
    public static void ThrowIfNullOrWhiteSpace(this string? input, [CallerMemberName] string? name = null)
    {
        input.ThrowIfNullOrEmpty();

        if (input.IsWhiteSpace())
            throw new ArgumentException("String cannot be whitespace", name);
    }

    /// <summary>
    /// Masks sensitive information in a string by replacing a portion of characters with asterisks.
    /// </summary>
    /// <param name="input">The input string to mask.</param>
    /// <returns>The masked string with sensitive information replaced by asterisks.</returns>
    [Pure]
    public static string Mask(this string input)
    {
        int len = input?.Length ?? 0;
        if (len == 0)
            return "";
        if (len <= 6)
            return len switch
            {
                1 => "*",
                2 => "**",
                3 => "***",
                4 => "****",
                5 => "*****",
                _ => "******"
            };

        return string.Create(len, input, static (dst, src) =>
        {
            dst[..^3].Fill('*');
            src.AsSpan(^3..).CopyTo(dst[^3..]);
        });
    }

    /// <summary>
    /// Formats a 10-digit, 11-digit, or 12-digit phone number string into a standard US phone number format.
    /// </summary>
    /// <remarks>
    /// This method uses Span&lt;T&gt; for efficient memory usage and performance. 
    /// It assumes the input is a valid 11-digit, or 12-digit number without any formatting.
    /// </remarks>
    /// <param name="str">The unformatted 11-digit, or 12-digit phone number string.</param>
    /// <returns>The phone number formatted as (XXX) XXX-XXXX.</returns>
    [Pure]
    public static string ToDisplayPhoneNumber(this string str)
    {
        if (str.Length == 10 || (str.Length == 11 && str[0] == '1') || (str.Length == 12 && str.StartsWith("+1")))
        {
            int offset = str.Length == 10 ? 0 : str.Length == 11 ? 1 : 2;

            return string.Create(14, (str, offset), static (destination, state) =>
            {
                (string source, int start) = state;
                destination[0] = '(';
                source.AsSpan(start, 3).CopyTo(destination[1..]);
                destination[4] = ')';
                destination[5] = ' ';
                source.AsSpan(start + 3, 3).CopyTo(destination[6..]);
                destination[9] = '-';
                source.AsSpan(start + 6, 4).CopyTo(destination[10..]);
            });
        }

        throw new ArgumentException("Invalid phone number format. Expected formats: 8887737326, 18887737326, or +18887737326");
    }

    /// <summary>
    /// Sanitizes the input phone number by removing all non-numeric characters,
    /// except for a leading plus sign if present.
    /// </summary>
    /// <param name="input">The input phone number as a string.</param>
    /// <returns>
    /// A sanitized phone number string containing only digits and possibly a leading plus sign.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the input is null or empty.
    /// </exception>
    [Pure]
    public static string SanitizePhoneNumber(this string input)
    {
        input.ThrowIfNullOrWhiteSpace();

        if ((input[0] == '+' || char.IsAsciiDigit(input[0])) && !input.AsSpan(1).ContainsAnyExceptInRange('0', '9'))
            return input;

        char[]? rented = null;
        Span<char> result = input.Length <= _largeStackAllocThreshold
            ? stackalloc char[input.Length]
            : (rented = ArrayPool<char>.Shared.Rent(input.Length));
        try
        {
            int written = 0;
            foreach (char c in input)
            {
                if (char.IsAsciiDigit(c) || (c == '+' && written == 0))
                    result[written++] = c;
            }

            return new string(result[..written]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Formats a given phone number into the 'tel:+countryCode' format.
    /// </summary>
    /// <param name="phoneNumber">The phone number to be formatted. It can include non-digit characters which will be removed.</param>
    /// <param name="countryCode">The country code to be prefixed to the phone number. Defaults to 1 for the US.</param>
    /// <returns>A formatted phone number string in the 'tel:+countryCode' format.</returns>
    /// <example>
    /// <code>
    /// string formattedNumber = "123-456-7890".ToTelFormat(); // Outputs: tel:+11234567890
    /// string formattedNumberWithCountryCode = "123-456-7890".ToTelFormat(44); // Outputs: tel:+441234567890
    /// </code>
    /// </example>
    [Pure]
    public static string ToTelFormat(this string phoneNumber, int countryCode = 1)
    {
        return ToPhoneUri(phoneNumber, countryCode, "tel:");
    }

    /// <summary>
    /// Converts the given email address to a <c>mailto:</c> URI format.
    /// </summary>
    /// <param name="email">The email address to convert.</param>
    /// <returns>A string formatted as <c>mailto:[email]</c>.</returns>
    [Pure]
    public static string ToMailToFormat(this string email)
    {
        return $"mailto:{email}";
    }

    /// <summary>
    /// Converts the given phone number to an <c>sms:</c> URI format, including the specified country code.
    /// </summary>
    /// <param name="phoneNumber">The phone number to convert.</param>
    /// <param name="countryCode">The numeric country code to prefix the number with. Defaults to <c>1</c> (US).</param>
    /// <returns>A string formatted as <c>sms:+[countryCode][cleanedNumber]</c>.</returns>
    [Pure]
    public static string ToSmsFormat(this string phoneNumber, int countryCode = 1)
    {
        return ToPhoneUri(phoneNumber, countryCode, "sms:");
    }

    private static string ToPhoneUri(string phoneNumber, int countryCode, string prefix)
    {
        phoneNumber.ThrowIfNullOrWhiteSpace();

        const int shortNumberLimit = 64;
        if (phoneNumber.Length <= shortNumberLimit)
        {
            // Reserve room for the scheme, '+', and any signed 32-bit country code.
            Span<char> buffer = stackalloc char[4 + 12 + shortNumberLimit];
            prefix.CopyTo(buffer);
            buffer[prefix.Length] = '+';
            int position = prefix.Length + 1;
            if ((uint)countryCode <= 9)
                buffer[position++] = (char)('0' + countryCode);
            else
            {
                countryCode.TryFormat(buffer[position..], out int written, provider: CultureInfo.InvariantCulture);
                position += written;
            }

            position += WritePhoneDigits(phoneNumber, buffer[position..]);
            return new string(buffer[..position]);
        }

        int phoneLength = phoneNumber[0] == '+' ? 1 : 0;
        foreach (char c in phoneNumber)
            if (char.IsAsciiDigit(c))
                phoneLength++;

        Span<char> countryCodeBuffer = stackalloc char[11];
        if (!countryCode.TryFormat(countryCodeBuffer, out int countryCodeLength, provider: CultureInfo.InvariantCulture))
            throw new InvalidOperationException("Could not format the country code.");

        int length = prefix.Length + 1 + countryCodeLength + phoneLength;
        return string.Create(length, (phoneNumber, countryCode, prefix), static (destination, state) =>
        {
            state.prefix.AsSpan().CopyTo(destination);
            int position = state.prefix.Length;
            destination[position++] = '+';

            state.countryCode.TryFormat(destination[position..], out int written, provider: CultureInfo.InvariantCulture);
            position += written;

            WritePhoneDigits(state.phoneNumber, destination[position..]);
        });
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WritePhoneDigits(string phoneNumber, Span<char> destination)
    {
        int written = 0;
        if (phoneNumber[0] == '+')
            destination[written++] = '+';

        foreach (char c in phoneNumber)
            if (char.IsAsciiDigit(c))
                destination[written++] = c;

        return written;
    }

    /// <summary>
    /// Extracts the file extension from the given file name.
    /// </summary>
    /// <param name="fileName">The name of the file from which to extract the extension.</param>
    /// <returns>The file extension without the leading dot, in lowercase. Returns an empty string if the file name does not have an extension.</returns>
    /// <exception cref="ArgumentException">Thrown when the <paramref name="fileName"/> is null or empty.</exception>
    [Pure]
    public static string ToFileExtension(this string fileName)
    {
        fileName.ThrowIfNullOrEmpty();

        ReadOnlySpan<char> ext = Path.GetExtension(fileName.AsSpan());
        if (ext.IsEmpty)
            return string.Empty;

        if (ext[0] == '.')
            ext = ext[1..];

        if (ext.IsEmpty)
            return string.Empty;

        return string.Create(ext.Length, ext, static (dst, src) =>
        {
            for (var i = 0; i < src.Length; i++)
                dst[i] = src[i]
                    .ToLowerInvariant(); // fast ASCII + Unicode fallback
        });
    }

    /// <summary>
    /// Converts a URI string to a filename by extracting the file name from the URI. If the provided string is not a uri, returns null.
    /// </summary>
    /// <param name="uri">The URI string to extract the file name from.</param>
    /// <returns>The file name extracted from the URI.</returns>
    /// <exception cref="UriFormatException">Thrown if the input string is not a valid URI.</exception>
    /// <example>
    /// <code>
    /// string uri = "http://www.example.com/path/to/your/file.txt";
    /// string fileName = uri.ToFilenameFromUri();
    /// Console.WriteLine(fileName); // Outputs: "file.txt"
    /// </code>
    /// </example>
    [Pure]
    public static string? ToFileNameFromUri(this string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? uriObj))
            return null;

        return Path.GetFileName(uriObj.AbsolutePath);
    }

    /// <summary>
    /// Converts a string to a <see cref="Uri"/> if valid and absolute; otherwise returns <c>null</c>.
    /// </summary>
    /// <param name="uri">The value to convert.</param>
    /// <returns>A parsed absolute <see cref="Uri"/> when valid; otherwise, null.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Uri? ToUri(this string? uri)
    {
        if (TryCreateExplicitAbsoluteUri(uri, out Uri? result))
            return result;

        return null;
    }

    /// <summary>
    /// Determines whether the value is a valid absolute URI.
    /// </summary>
    /// <param name="value">The value to validate.</param>
    /// <returns><c>true</c> if the value is a valid absolute URI; otherwise, <c>false</c>.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsUri(this string? value)
    {
        return TryCreateExplicitAbsoluteUri(value, out Uri? uri);
    }

    [Pure]
    private static bool TryCreateExplicitAbsoluteUri(string? value, out Uri? uri)
    {
        uri = null;

        if (!HasExplicitUriScheme(value))
            return false;

        return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.IsAbsoluteUri;
    }

    [Pure]
    private static bool HasExplicitUriScheme(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        int colonIndex = value.IndexOf(':');

        if (colonIndex <= 0)
            return false;

        // Treat Windows drive paths as paths, not one-letter custom URI schemes.
        if (colonIndex == 1 && value.Length > 2 && (value[2] == '\\' || value[2] == '/' && (value.Length == 3 || value[3] != '/')))
            return false;

        if (!IsUriSchemeFirstChar(value[0]))
            return false;

        for (var i = 1; i < colonIndex; i++)
        {
            if (!IsUriSchemeChar(value[i]))
                return false;
        }

        return true;
    }

    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsUriSchemeFirstChar(char value)
    {
        return value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
    }

    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsUriSchemeChar(char value)
    {
        return IsUriSchemeFirstChar(value) || value is >= '0' and <= '9' or '+' or '-' or '.';
    }

    /// <summary>
    /// Performs a lightweight HTTP/HTTPS URI check by requiring a scheme and rejecting whitespace or control characters.
    /// </summary>
    /// <param name="value">The candidate URI text.</param>
    /// <returns>True when the text passes the lightweight check.</returns>
    [Pure]
    public static bool IsHttpUriLike(this string? value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        ReadOnlySpan<char> span = value.AsSpan();

        if (!span.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !span.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int first = span.IndexOfAnyExceptInRange('!', '~');
        if (first < 0)
            return true;

        for (int i = first; i < span.Length; i++)
        {
            if (char.IsWhiteSpace(span[i]) || char.IsControl(span[i]))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Compares the current string with the specified string, ignoring case using ordinal comparison.
    /// </summary>
    /// <param name="str">The current string instance.</param>
    /// <param name="value">The string to compare against.</param>
    /// <returns>True if the strings are equal ignoring case; otherwise, false.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool EqualsIgnoreCase(this string str, string value)
    {
        return str.Equals(value, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines whether the beginning of the current string matches the specified string, ignoring case using ordinal comparison.
    /// </summary>
    /// <param name="str">The current string instance.</param>
    /// <param name="value">The string to compare against.</param>
    /// <returns>True if the current string starts with the specified string ignoring case; otherwise, false.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool StartsWithIgnoreCase(this string str, string value)
    {
        return str.StartsWith(value, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines whether the end of the current string matches the specified string, ignoring case using ordinal comparison.
    /// </summary>
    /// <param name="str">The current string instance.</param>
    /// <param name="value">The string to compare against.</param>
    /// <returns>True if the current string ends with the specified string ignoring case; otherwise, false.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool EndsWithIgnoreCase(this string str, string value)
    {
        return str.EndsWith(value, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines whether the specified <paramref name="value"/> occurs within the current string
    /// using an ordinal (case-insensitive) comparison.
    /// </summary>
    /// <param name="str">The string to search in.</param>
    /// <param name="value">The string to seek.</param>
    /// <returns><see langword="true"/> if <paramref name="value"/> is found in <paramref name="str"/>; otherwise, <see langword="false"/>.</returns>
    [Pure]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool ContainsIgnoreCase(this string str, string value)
    {
        return str.Contains(value, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Removes Markdown-style triple backtick code block markers (e.g., <c>```csharp</c>) from the start and end of the string.
    /// </summary>
    /// <param name="input">The input string that may contain Markdown code block delimiters.</param>
    /// <returns>
    /// A trimmed string with the opening <c>```</c> marker (and optional language identifier) and the closing <c>```</c> removed,
    /// or the original string if it is null, empty, or whitespace.
    /// </returns>
    /// <remarks>
    /// This method trims leading and trailing whitespace, removes an optional opening Markdown code fence (e.g., <c>```js\n</c>),
    /// and also strips a closing <c>```</c> if present. The content between the markers is preserved as-is.
    /// </remarks>
    [Pure]
    public static string RemoveCodeBlockMarkers(this string input)
    {
        if (input.IsNullOrWhiteSpace())
            return input;

        ReadOnlySpan<char> raw = input.AsSpan();
        ReadOnlySpan<char> s = raw.Trim();

        // If already clean and no fences, return original reference
        bool hasOuterWs = raw.Length != s.Length;
        bool mightHaveFence = raw.Length >= 3 && (raw.StartsWith("```".AsSpan()) || raw.EndsWith("```".AsSpan()));

        if (!hasOuterWs && !mightHaveFence)
            return input;

        var start = 0;
        if (s.StartsWith("```".AsSpan()))
        {
            int i = s[3..].IndexOfAny('\n', '\r');
            if (i >= 0)
            {
                i += 3;
                if (s[i] == '\r' && i + 1 < s.Length && s[i + 1] == '\n')
                    i++;
                start = i + 1;
            }
        }

        int end = s.Length;
        if (end >= 3 && s[(end - 3)..]
                .SequenceEqual("```".AsSpan()))
        {
            end -= 3;
            while (end > start && s[end - 1]
                       .IsWhiteSpaceFast())
                end--;
        }

        ReadOnlySpan<char> span = s.Slice(start, Math.Max(0, end - start));

        // If result equals original input, return original ref
        if (span.Length == raw.Length)
            return input;

        return new string(span);
    }

    /// <summary>
    /// Attempts to determine the correct <see cref="Encoding"/> from a response or request
    /// <c>Content-Type</c> header string.  
    /// </summary>
    /// <param name="contentType">
    /// The Content-Type header value, such as <c>"application/json; charset=utf-16"</c>.  
    /// If <c>null</c> or no valid <c>charset</c> is specified, UTF-8 is returned.
    /// </param>
    /// <returns>
    /// A <see cref="Encoding"/> instance representing the declared <c>charset</c>, or
    /// <see cref="Encoding.UTF8"/> if no charset is specified or the charset is invalid.
    /// </returns>
    /// <remarks>
    /// This method performs lightweight parsing of the <c>charset=</c> parameter.  
    /// Any exceptions when resolving the encoding (e.g., unsupported or malformed values) 
    /// are caught and ignored, falling back to UTF-8.
    /// </remarks>
    [Pure]
    public static Encoding GetEncoding(this string? contentType)
    {
        if (contentType.IsNullOrEmpty())
            return Encoding.UTF8;

        ReadOnlySpan<char> s = contentType.AsSpan();
        int idx = s.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return Encoding.UTF8;

        ReadOnlySpan<char> rest = s[(idx + 8)..];
        int semi = rest.IndexOf(';');
        if (semi >= 0)
            rest = rest[..semi];

        rest = rest.Trim().Trim('"');

        if (rest.Equals("utf-8".AsSpan(), StringComparison.OrdinalIgnoreCase) ||
            rest.Equals("utf8".AsSpan(), StringComparison.OrdinalIgnoreCase))
            return Encoding.UTF8;

        if (rest.Equals("utf-16".AsSpan(), StringComparison.OrdinalIgnoreCase) ||
            rest.Equals("utf16".AsSpan(), StringComparison.OrdinalIgnoreCase) ||
            rest.Equals("unicode".AsSpan(), StringComparison.OrdinalIgnoreCase))
            return Encoding.Unicode;

        if (rest.Equals("us-ascii", StringComparison.OrdinalIgnoreCase) ||
            rest.Equals("ascii", StringComparison.OrdinalIgnoreCase))
            return Encoding.ASCII;

        if (rest.Equals("iso-8859-1", StringComparison.OrdinalIgnoreCase) ||
            rest.Equals("latin1", StringComparison.OrdinalIgnoreCase))
            return Encoding.Latin1;

        if (rest.Equals("utf-32", StringComparison.OrdinalIgnoreCase) ||
            rest.Equals("utf32", StringComparison.OrdinalIgnoreCase))
            return Encoding.UTF32;

        if (rest.Equals("utf-16be", StringComparison.OrdinalIgnoreCase) ||
            rest.Equals("unicodefffe", StringComparison.OrdinalIgnoreCase))
            return Encoding.BigEndianUnicode;

        try
        {
            return Encoding.GetEncoding(rest.ToString());
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }
}
