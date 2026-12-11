using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dnvlf.Devices;

/// <summary>A parsed WQL query: "SELECT props FROM class [WITHIN n] [WHERE condition]".</summary>
internal sealed class WqlQuery
{
    /// <summary>Class the query reads, such as Win32_PnPEntity.</summary>
    public string ClassName;

    /// <summary>Selected properties; empty for "*".</summary>
    public List<string> Properties = new List<string>();

    /// <summary>The WHERE condition; null when there is none.</summary>
    public WqlNode Condition;
}

/// <summary>A node of a WHERE condition.</summary>
internal sealed class WqlNode
{
    /// <summary>AND, OR, NOT, or a comparison operator (=, &lt;&gt;, &lt;, &gt;, &lt;=, &gt;=, LIKE, ISA, ISNULL, ISNOTNULL).</summary>
    public string Operator;

    /// <summary>Operands of AND and OR; the operand of NOT is <see cref="Left"/>.</summary>
    public WqlNode Left;

    /// <summary>Second operand of AND and OR.</summary>
    public WqlNode Right;

    /// <summary>Property of a comparison, dotted for embedded objects (TargetInstance.Name).</summary>
    public string Property;

    /// <summary>Constant of a comparison: string, number or boolean.</summary>
    public object Value;
}

/// <summary>
/// The part of WQL that apps use to find devices and watch for them: SELECT with a property list or "*",
/// FROM, WITHIN, WHERE with =, &lt;&gt;, !=, &lt;, &gt;, &lt;=, &gt;=, LIKE (%, _ and [ ] as in WMI, ignoring case),
/// ISA, IS [NOT] NULL, AND, OR, NOT and parentheses. String comparisons ignore case, as in WMI.
/// </summary>
internal static class Wql
{
    /// <summary>Parses a query.</summary>
    /// <param name="text">The query.</param>
    /// <returns>The query.</returns>
    /// <exception cref="FormatException">The text is not a query of this subset.</exception>
    public static WqlQuery Parse(string text)
    {
        List<string> tokens = Tokenize(text);
        int position = 0;
        WqlQuery query = new WqlQuery();
        Expect(tokens, ref position, "SELECT");
        if (Peek(tokens, position) == "*")
        {
            position++;
        }
        else
        {
            query.Properties.Add(tokens[position++]);
            while (Peek(tokens, position) == ",")
            {
                position++;
                query.Properties.Add(tokens[position++]);
            }
        }
        Expect(tokens, ref position, "FROM");
        query.ClassName = tokens[position++];
        if (IsKeyword(Peek(tokens, position), "WITHIN"))
        {
            position += 2;
        }
        if (IsKeyword(Peek(tokens, position), "WHERE"))
        {
            position++;
            query.Condition = ParseOr(tokens, ref position);
        }
        return query;
    }

    /// <summary>Evaluates a condition against an object.</summary>
    /// <param name="node">The condition; null is true.</param>
    /// <param name="lookup">Reads a property (dotted for embedded objects); null when it is missing.</param>
    /// <param name="isA">Whether a property holds an object of a class or one derived from it.</param>
    /// <returns>Whether the object matches.</returns>
    public static bool Matches(WqlNode node, Func<string, object> lookup, Func<string, string, bool> isA)
    {
        if (node == null)
        {
            return true;
        }
        switch (node.Operator)
        {
            case "AND":
                return Matches(node.Left, lookup, isA) && Matches(node.Right, lookup, isA);
            case "OR":
                return Matches(node.Left, lookup, isA) || Matches(node.Right, lookup, isA);
            case "NOT":
                return !Matches(node.Left, lookup, isA);
            case "ISNULL":
                return lookup(node.Property) == null;
            case "ISNOTNULL":
                return lookup(node.Property) != null;
            case "ISA":
                return isA(node.Property, Convert.ToString(node.Value, CultureInfo.InvariantCulture));
            case "LIKE":
                object text = lookup(node.Property);
                return text != null && LikeToRegex(Convert.ToString(node.Value, CultureInfo.InvariantCulture))
                    .IsMatch(Convert.ToString(text, CultureInfo.InvariantCulture));
            default:
                return Compare(lookup(node.Property), node.Value, node.Operator);
        }
    }

    /// <summary>Compares a property with a constant: as numbers when both are numbers, else as text ignoring case.</summary>
    private static bool Compare(object actual, object expected, string op)
    {
        if (actual == null)
        {
            return false;
        }
        int order;
        if (expected is double number && double.TryParse(Convert.ToString(actual, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            order = value.CompareTo(number);
        }
        else if (expected is bool flag && actual is bool actualFlag)
        {
            order = actualFlag == flag ? 0 : 1;
        }
        else
        {
            order = string.Compare(Convert.ToString(actual, CultureInfo.InvariantCulture), Convert.ToString(expected, CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        }
        return op switch
        {
            "=" => order == 0,
            "<>" => order != 0,
            "<" => order < 0,
            ">" => order > 0,
            "<=" => order <= 0,
            ">=" => order >= 0,
            _ => false,
        };
    }

    /// <summary>Turns a WQL LIKE pattern into a regex: % any run, _ one character, [ ] a set.</summary>
    private static Regex LikeToRegex(string pattern)
    {
        StringBuilder regex = new StringBuilder("^");
        for (int index = 0; index < pattern.Length; index++)
        {
            char c = pattern[index];
            if (c == '%')
            {
                regex.Append(".*");
            }
            else if (c == '_')
            {
                regex.Append('.');
            }
            else if (c == '[')
            {
                int end = pattern.IndexOf(']', index + 1);
                if (end < 0)
                {
                    regex.Append(@"\[");
                    continue;
                }
                string set = pattern.Substring(index + 1, end - index - 1);
                regex.Append('[').Append(set.StartsWith('^') ? "^" + Regex.Escape(set.Substring(1)) : Regex.Escape(set)).Append(']');
                index = end;
            }
            else
            {
                regex.Append(Regex.Escape(c.ToString()));
            }
        }
        return new Regex(regex.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
    }

    /// <summary>OR of ANDs.</summary>
    private static WqlNode ParseOr(List<string> tokens, ref int position)
    {
        WqlNode left = ParseAnd(tokens, ref position);
        while (IsKeyword(Peek(tokens, position), "OR"))
        {
            position++;
            left = new WqlNode { Operator = "OR", Left = left, Right = ParseAnd(tokens, ref position) };
        }
        return left;
    }

    /// <summary>AND of NOTs.</summary>
    private static WqlNode ParseAnd(List<string> tokens, ref int position)
    {
        WqlNode left = ParseNot(tokens, ref position);
        while (IsKeyword(Peek(tokens, position), "AND"))
        {
            position++;
            left = new WqlNode { Operator = "AND", Left = left, Right = ParseNot(tokens, ref position) };
        }
        return left;
    }

    /// <summary>NOT, a parenthesised condition or a comparison.</summary>
    private static WqlNode ParseNot(List<string> tokens, ref int position)
    {
        string token = Peek(tokens, position);
        if (IsKeyword(token, "NOT"))
        {
            position++;
            return new WqlNode { Operator = "NOT", Left = ParseNot(tokens, ref position) };
        }
        if (token == "(")
        {
            position++;
            WqlNode inner = ParseOr(tokens, ref position);
            Expect(tokens, ref position, ")");
            return inner;
        }
        string property = tokens[position++];
        string op = Peek(tokens, position) ?? throw new FormatException("WQL: condition ends after " + property);
        position++;
        if (IsKeyword(op, "IS"))
        {
            bool negated = IsKeyword(Peek(tokens, position), "NOT");
            position += negated ? 1 : 0;
            Expect(tokens, ref position, "NULL");
            return new WqlNode { Operator = negated ? "ISNOTNULL" : "ISNULL", Property = property };
        }
        string normalized = op == "!=" ? "<>" : op.ToUpperInvariant();
        object value = ParseValue(tokens[position++]);
        return new WqlNode { Operator = normalized, Property = property, Value = value };
    }

    /// <summary>A string, number, TRUE, FALSE or bare word.</summary>
    private static object ParseValue(string token)
    {
        if (token.Length >= 2 && (token[0] == '\'' || token[0] == '"'))
        {
            return token.Substring(1, token.Length - 2);
        }
        if (IsKeyword(token, "TRUE") || IsKeyword(token, "FALSE"))
        {
            return IsKeyword(token, "TRUE");
        }
        if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
        {
            return number;
        }
        return token;
    }

    /// <summary>Splits a query into words, strings, numbers and operators.</summary>
    private static List<string> Tokenize(string text)
    {
        List<string> tokens = new List<string>();
        int index = 0;
        while (index < text.Length)
        {
            char c = text[index];
            if (char.IsWhiteSpace(c))
            {
                index++;
            }
            else if (c == '\'' || c == '"')
            {
                StringBuilder value = new StringBuilder().Append(c);
                index++;
                while (index < text.Length && text[index] != c)
                {
                    if (text[index] == '\\' && index + 1 < text.Length)
                    {
                        index++;
                    }
                    value.Append(text[index++]);
                }
                tokens.Add(value.Append(c).ToString());
                index++;
            }
            else if ("<>!=".IndexOf(c) >= 0)
            {
                int length = index + 1 < text.Length && "=>".IndexOf(text[index + 1]) >= 0 && c != '=' ? 2 : 1;
                tokens.Add(text.Substring(index, length));
                index += length;
            }
            else if ("(),*".IndexOf(c) >= 0)
            {
                tokens.Add(c.ToString());
                index++;
            }
            else
            {
                int start = index;
                while (index < text.Length && !char.IsWhiteSpace(text[index]) && "<>!=(),'\"".IndexOf(text[index]) < 0)
                {
                    index++;
                }
                tokens.Add(text.Substring(start, index - start));
            }
        }
        return tokens;
    }

    /// <summary>The token at a position; null past the end.</summary>
    private static string Peek(List<string> tokens, int position)
    {
        return position < tokens.Count ? tokens[position] : null;
    }

    /// <summary>Whether a token is a keyword, ignoring case.</summary>
    private static bool IsKeyword(string token, string keyword)
    {
        return string.Equals(token, keyword, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Consumes an expected keyword or symbol.</summary>
    private static void Expect(List<string> tokens, ref int position, string expected)
    {
        if (!IsKeyword(Peek(tokens, position), expected))
        {
            throw new FormatException("WQL: expected " + expected + " at '" + (Peek(tokens, position) ?? "end") + "'");
        }
        position++;
    }
}
