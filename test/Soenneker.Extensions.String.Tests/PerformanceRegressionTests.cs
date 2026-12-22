using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwesomeAssertions;

namespace Soenneker.Extensions.String.Tests;

public class PerformanceRegressionTests
{
    [Test]
    public void Ids_preserve_empty_fields_repetitions_and_non_ascii_digits()
    {
        ":test:test:rest::0:9:\u0661:".ToIds()!.Should().Equal("", "test", "test", "rest", "", "0", "9", "\u0661", "");
        "test:test".ToIds()!.Should().Equal("test", "test");
    }

    [Test]
    public void Comma_fields_preserve_order_and_trim_before_comparing()
    {
        const string input = "test, \u3000test, rest,0,9,\u0661";
        List<string> dense = input.FromCommaSeparatedToList();
        dense.Should().Equal("test", "test", "rest", "0", "9", "\u0661");
        List<string> sparse = (input + new string(',', 256)).FromCommaSeparatedToList();
        sparse.Should().Equal(dense);
        sparse.Capacity.Should().Be(dense.Count);
    }

    [Test]
    public void Unix_line_breaks_preserve_lone_carriage_returns_in_long_text()
    {
        string prefix = new string('x', 512);
        string unix = prefix + "\n";
        unix.ToUnixLineBreaks().Should().BeSameAs(unix);
        (prefix + "\r\n").ToUnixLineBreaks().Should().Be(unix);
        (prefix + "\r\r\nx\r\n\r").ToUnixLineBreaks().Should().Be(prefix + "\r\nx\n\r");
    }

    [Test]
    public void Padded_fields_and_empty_ids_preserve_their_respective_split_rules()
    {
        string input = "one" + string.Concat(Enumerable.Repeat(",  ", 512)) + ", two ";
        List<string> fields = input.FromCommaSeparatedToList();
        fields.Should().Equal("one", "two");
        fields.Capacity.Should().Be(2);
        ":a::b:".ToIds()!.Should().Equal("", "a", "", "b", "");
    }

    [Test]
    public void Whitespace_search_matches_every_utf16_character()
    {
        for (int i = 0; i <= char.MaxValue; i++)
        {
            char c = (char)i;
            string value = "a" + c + "b";
            value.RemoveWhiteSpace().Should().Be(char.IsWhiteSpace(c) ? "ab" : value);
        }
    }

    [Test]
    public void Ordinal_casing_preserves_non_ascii_at_vector_boundaries()
    {
        foreach (int length in new[] { 0, 1, 15, 16, 17, 31, 32, 33, 63, 64, 65, 511, 512, 513, 4096 })
        {
            string input = string.Concat(Enumerable.Range(0, length).Select(i => "aZ09éÉ\ud800\udc00"[i % 8]));
            string lower = string.Concat(input.Select(c => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c));
            string upper = string.Concat(input.Select(c => c is >= 'a' and <= 'z' ? (char)(c - 32) : c));
            // Bind to this library rather than the ordinal-casing polyfill imported by TUnit.
            StringExtension.ToLowerOrdinal(input).Should().Be(lower);
            StringExtension.ToUpperOrdinal(input).Should().Be(upper);
        }
    }

    [Test]
    public void Unchanged_slugs_and_unsplit_items_reuse_input()
    {
        foreach (string input in new[] { "hello-world", "hello_world", "école", new string('a', 4096) })
        {
            ReferenceEquals(input.Slugify(), input).Should().BeTrue();
            ReferenceEquals(input.SplitTrimmedNonEmpty(',')![0], input).Should().BeTrue();
            ReferenceEquals(input.FromCommaSeparatedToList()[0], input).Should().BeTrue();
            ReferenceEquals(input.ToIds()![0], input).Should().BeTrue();
        }
    }

    [Test]
    public void Secure_shuffle_preserves_characters_and_single_character_identity()
    {
        foreach (string input in new[] { "", "a", "aabbcc", new string('x', 1024) + "0123456789" })
            input.SecureShuffle().Order().Should().Equal(input.Order());
        const string single = "a";
        ReferenceEquals(single.SecureShuffle(), single).Should().BeTrue();
    }

    [Test]
    public void Slug_transformation_handles_long_ascii_runs_and_boundaries()
    {
        foreach (int length in new[] { 15, 16, 17, 31, 32, 33, 127, 128, 129, 511, 512, 513, 4096 })
        {
            string plain = new string('a', length);
            (" Hello___WORLD!! " + plain).Slugify().Should().Be("hello_world-" + plain);
            (plain + "!").Slugify().Should().Be(plain);
            ("_" + plain + "__").Slugify().Should().Be(plain);
            new string('A', length).Slugify().Should().Be(plain);
            (plain + " é " + plain).Slugify().Should().Be(plain + "-é-" + plain);
        }
    }

    [Test]
    [Arguments("-+8=", "\ufffd\ufffd")]
    [Arguments("-+8", "\ufffd\ufffd")]
    [Arguments("SGVsbG8", "Hello")]
    [Arguments(" SGVsbG8=\r\n", "Hello")]
    public void Base64_retains_mixed_alphabet_and_whitespace_support(string input, string expected)
    {
        input.ToStringFromBase64().Should().Be(expected);
    }

    [Test]
    public void Sparse_fields_skip_padding_but_preserve_internal_whitespace()
    {
        foreach (string padding in new[] { " ", "\t", "", " ,\t" })
        {
            string input = " a b," + string.Concat(Enumerable.Repeat(padding + ",", 15000)) + "\u2003, c\td ,";
            List<string> fields = input.FromCommaSeparatedToList();
            fields.Should().Equal("a b", "c\td");
            fields.Capacity.Should().Be(2);
        }
    }

    [Test]
    public void Long_filters_preserve_unicode_and_remove_adjacent_and_final_matches()
    {
        foreach (int length in new[] { 126, 127, 128, 511, 512, 513, 4096 })
        {
            string digits = new string('9', length);
            ("\u0661-" + digits).RemoveNonDigits().Should().Be("\u0661" + digits);
            ("--" + digits + "-" + digits + "-").RemoveDashes().Should().Be(digits + digits);
            foreach (string input in new[] { "é " + digits + " ", "a\t" + digits, " " + digits + "\u2003" })
            {
                input.RemoveWhiteSpace().Should().Be(string.Concat(input.Where(c => !char.IsWhiteSpace(c))));
                input.ToDashesFromWhiteSpace().Should().Be(string.Concat(input.Select(c => char.IsWhiteSpace(c) ? '-' : c)));
            }
        }
    }

    [Test]
    public void Enumerable_equality_distinguishes_null_from_empty_and_respects_comparison()
    {
        string[] candidates = [null!, "Hello"];
        foreach (IEnumerable<string> values in new IEnumerable<string>[] { candidates, candidates.ToList(), candidates.Where(_ => true) })
        {
            "".EqualsAny(values).Should().BeFalse();
            StringExtension.EqualsAny(null!, values).Should().BeTrue();
            "HELLO".EqualsAny(values, StringComparison.OrdinalIgnoreCase).Should().BeTrue();
            "HELLO".EqualsAny(values, StringComparison.Ordinal).Should().BeFalse();
        }
    }

    [Test]
    public void Encoders_preserve_output_at_buffer_boundaries()
    {
        foreach (int length in new[] { 63, 64, 65, 511, 512, 513 })
        {
            string text = new string('\u6f22', length - 1) + '\ud800';
            text.ToBase64().Should().Be(Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));

            string digits = new string('2', length - 3);
            string number = "+ (" + digits;
            number.ToTelFormat(int.MinValue).Should().Be("tel:+-2147483648+" + digits);
            number.ToSmsFormat(44).Should().Be("sms:+44+" + digits);
            number.SanitizePhoneNumber().Should().Be("+" + digits);
            (" + " + digits).SanitizePhoneNumber().Should().Be("+" + digits);
        }
    }
}
