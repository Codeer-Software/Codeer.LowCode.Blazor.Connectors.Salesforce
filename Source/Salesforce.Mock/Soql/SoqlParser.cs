using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Salesforce.Mock.Soql
{
    enum SoqlTokenKind { Ident, String, Number, Date, DateTime, Time, LParen, RParen, Comma, Operator, End }

    sealed class SoqlToken
    {
        public SoqlTokenKind Kind { get; init; }
        public string Text { get; init; } = string.Empty;
        public object? Value { get; init; }
        public string? LikeRegex { get; init; }
        public int Position { get; init; }

        public bool IsKeyword(string keyword) => Kind == SoqlTokenKind.Ident && string.Equals(Text, keyword, StringComparison.OrdinalIgnoreCase);
        public override string ToString() => Kind == SoqlTokenKind.End ? "<end>" : Text;
    }

    /// <summary>SOQL の字句。</summary>
    static class SoqlLexer
    {
        /// <summary>1 つの文字リテラルの長さの上限 (実物の WHERE の文字列の上限)。</summary>
        public const int MaxStringLiteralLength = 4000;

        static readonly Regex DateTimeLiteral = new(@"\G\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})?)?", RegexOptions.CultureInvariant);
        static readonly Regex TimeLiteral = new(@"\G\d{2}:\d{2}:\d{2}(\.\d+)?Z?", RegexOptions.CultureInvariant);
        static readonly Regex NumberLiteral = new(@"\G[+-]?\d+(\.\d+)?", RegexOptions.CultureInvariant);

        public static List<SoqlToken> Tokenize(string text)
        {
            var tokens = new List<SoqlToken>();
            var i = 0;
            while (true)
            {
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                if (i >= text.Length) break;
                var c = text[i];
                var start = i;
                if (char.IsAsciiLetter(c) || c == '_')
                {
                    while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_' ||
                        (text[i] == '.' && i + 1 < text.Length && (char.IsAsciiLetter(text[i + 1]) || text[i + 1] == '_')))) i++;
                    if (i < text.Length && text[i] == '.') throw MockApiException.Malformed($"unexpected token: '{text[start..(i + 1)]}'");
                    tokens.Add(new SoqlToken { Kind = SoqlTokenKind.Ident, Text = text[start..i], Position = start });
                    continue;
                }
                if (c == '\'')
                {
                    tokens.Add(ReadString(text, ref i));
                    continue;
                }
                if (char.IsAsciiDigit(c) || ((c == '-' || c == '+') && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1])))
                {
                    tokens.Add(ReadNumberOrDate(text, ref i));
                    continue;
                }
                switch (c)
                {
                    case '(': tokens.Add(new SoqlToken { Kind = SoqlTokenKind.LParen, Text = "(", Position = i++ }); continue;
                    case ')': tokens.Add(new SoqlToken { Kind = SoqlTokenKind.RParen, Text = ")", Position = i++ }); continue;
                    case ',': tokens.Add(new SoqlToken { Kind = SoqlTokenKind.Comma, Text = ",", Position = i++ }); continue;
                    case '=': tokens.Add(new SoqlToken { Kind = SoqlTokenKind.Operator, Text = "=", Position = i++ }); continue;
                    case '!':
                        if (i + 1 < text.Length && text[i + 1] == '=')
                        {
                            tokens.Add(new SoqlToken { Kind = SoqlTokenKind.Operator, Text = "!=", Position = i });
                            i += 2;
                            continue;
                        }
                        break;
                    case '<':
                    case '>':
                        if (c == '<' && i + 1 < text.Length && text[i + 1] == '>') throw MockApiException.NotSent("the operator <> (use !=)");
                        if (i + 1 < text.Length && text[i + 1] == '=')
                        {
                            tokens.Add(new SoqlToken { Kind = SoqlTokenKind.Operator, Text = c + "=", Position = i });
                            i += 2;
                        }
                        else
                        {
                            tokens.Add(new SoqlToken { Kind = SoqlTokenKind.Operator, Text = c.ToString(), Position = i++ });
                        }
                        continue;
                    case ':':
                        throw MockApiException.NotSent("bind variables / date literals with ':'");
                }
                throw MockApiException.Malformed($"unexpected token: '{c}'");
            }
            tokens.Add(new SoqlToken { Kind = SoqlTokenKind.End, Position = text.Length });
            return tokens;
        }

        static SoqlToken ReadString(string text, ref int i)
        {
            var start = i;
            i++;
            var value = new StringBuilder();
            var regex = new StringBuilder("^");
            while (true)
            {
                if (i >= text.Length) throw MockApiException.Malformed("unterminated string literal");
                var c = text[i];
                if (c == '\'')
                {
                    i++;
                    break;
                }
                if (c == '\\')
                {
                    if (i + 1 >= text.Length) throw MockApiException.Malformed("unterminated string literal");
                    var e = text[i + 1];
                    i += 2;
                    char decoded;
                    switch (e)
                    {
                        case 'n': case 'N': decoded = '\n'; break;
                        case 'r': case 'R': decoded = '\r'; break;
                        case 't': case 'T': decoded = '\t'; break;
                        case 'f': case 'F': decoded = '\f'; break;
                        case 'b': case 'B': decoded = '\a'; break;
                        case '\'': decoded = '\''; break;
                        case '"': decoded = '"'; break;
                        case '\\': decoded = '\\'; break;
                        case '%': decoded = '%'; break;
                        case '_': decoded = '_'; break;
                        case 'u':
                        case 'U':
                            if (i + 4 > text.Length || !int.TryParse(text.AsSpan(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                                throw MockApiException.Malformed("Invalid string literal: bad \\u escape");
                            decoded = (char)code;
                            i += 4;
                            break;
                        default:
                            throw MockApiException.Malformed($"Invalid string literal '\\{e}'. Illegal character sequence '\\{e}' in string literal.");
                    }
                    value.Append(decoded);
                    regex.Append(Regex.Escape(decoded.ToString()));
                    continue;
                }
                value.Append(c);
                regex.Append(c switch
                {
                    '%' => ".*",
                    '_' => ".",
                    _ => Regex.Escape(c.ToString()),
                });
                i++;
            }
            regex.Append('$');
            if (value.Length > MaxStringLiteralLength)
                throw MockApiException.Malformed($"String literal is too long (more than {MaxStringLiteralLength.ToString(CultureInfo.InvariantCulture)} characters)");
            return new SoqlToken { Kind = SoqlTokenKind.String, Text = text[start..i], Value = value.ToString(), LikeRegex = regex.ToString(), Position = start };
        }

        static SoqlToken ReadNumberOrDate(string text, ref int i)
        {
            var start = i;
            if (char.IsAsciiDigit(text[i]))
            {
                var dt = DateTimeLiteral.Match(text, i);
                if (dt.Success)
                {
                    var literal = dt.Value;
                    i += dt.Length;
                    if (!dt.Groups[1].Success)
                    {
                        var date = MockValues.ParseDate(literal) ?? throw MockApiException.Malformed($"invalid date: {literal}");
                        return new SoqlToken { Kind = SoqlTokenKind.Date, Text = literal, Value = date, Position = start };
                    }
                    if (dt.Groups[2].Success) throw MockApiException.Malformed($"invalid date time: {literal} (fractional seconds are not accepted)");
                    if (!dt.Groups[3].Success) throw MockApiException.Malformed($"invalid date time: {literal} (a time zone is required)");
                    var value = MockValues.ParseDateTime(literal) ?? throw MockApiException.Malformed($"invalid date time: {literal}");
                    return new SoqlToken { Kind = SoqlTokenKind.DateTime, Text = literal, Value = value, Position = start };
                }
                var time = TimeLiteral.Match(text, i);
                if (time.Success)
                {
                    var literal = time.Value;
                    i += time.Length;
                    var value = MockValues.ParseTime(literal) ?? throw MockApiException.Malformed($"invalid time: {literal}");
                    return new SoqlToken { Kind = SoqlTokenKind.Time, Text = literal, Value = value, Position = start };
                }
            }
            var m = NumberLiteral.Match(text, i);
            i += m.Length;
            if (i < text.Length && (text[i] == 'e' || text[i] == 'E')) throw MockApiException.NotSent($"a number in exponent notation ({text[start..Math.Min(text.Length, i + 4)]}...)");
            if (i < text.Length && (char.IsAsciiLetter(text[i]) || text[i] == '_' || text[i] == '.')) throw MockApiException.Malformed($"unexpected token: '{text[start..(i + 1)]}'");
            var number = decimal.Parse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
            return new SoqlToken { Kind = SoqlTokenKind.Number, Text = m.Value, Value = number, Position = start };
        }
    }

    /// <summary>
    /// SOQL の構文解析。モックが受け付ける形 (コネクターが送りうる形) だけを木にし、ほかは 400 (MALFORMED_QUERY)。
    /// AND と OR を括弧なしで混ぜた条件は実物と同じく断る。
    /// </summary>
    sealed class SoqlParser
    {
        static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "LIKE", "NULL", "TRUE", "FALSE", "GROUP", "BY", "HAVING", "ORDER", "ASC", "DESC",
            "NULLS", "FIRST", "LAST", "LIMIT", "OFFSET", "INCLUDES", "EXCLUDES", "WITH", "FOR", "USING", "TYPEOF", "ROLLUP", "CUBE", "UPDATE", "VIEW", "REFERENCE", "ALL", "ROWS",
        };

        static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase)
        {
            "COUNT", "COUNT_DISTINCT", "SUM", "AVG", "MIN", "MAX", "DAY_ONLY", "HOUR_IN_DAY",
        };

        readonly List<SoqlToken> _tokens;
        int _index;

        SoqlParser(List<SoqlToken> tokens) => _tokens = tokens;

        public static SoqlQuery Parse(string soql)
        {
            var parser = new SoqlParser(SoqlLexer.Tokenize(soql));
            var query = parser.ParseQuery(isSubquery: false);
            parser.Expect(SoqlTokenKind.End);
            return query;
        }

        SoqlToken Current => _tokens[_index];
        SoqlToken Next() => _tokens[_index++];

        bool AcceptKeyword(string keyword)
        {
            if (!Current.IsKeyword(keyword)) return false;
            _index++;
            return true;
        }

        void ExpectKeyword(string keyword)
        {
            if (!AcceptKeyword(keyword)) throw Unexpected();
        }

        SoqlToken Expect(SoqlTokenKind kind)
        {
            if (Current.Kind != kind) throw Unexpected();
            return Next();
        }

        MockApiException Unexpected()
            => MockApiException.Malformed(Current.Kind == SoqlTokenKind.End ? "unexpected end of query" : $"unexpected token: '{Current.Text}'");

        SoqlQuery ParseQuery(bool isSubquery)
        {
            var query = new SoqlQuery();
            ExpectKeyword("SELECT");
            ParseSelectList(query, isSubquery);
            ExpectKeyword("FROM");
            var from = Expect(SoqlTokenKind.Ident);
            if (from.Text.Contains('.') || Reserved.Contains(from.Text)) throw MockApiException.Malformed($"unexpected token: '{from.Text}'");
            query.From = from.Text;
            if (Current.Kind == SoqlTokenKind.Ident && !Reserved.Contains(Current.Text))
                throw MockApiException.NotSent($"an alias of the object ({Current.Text})");
            if (Current.IsKeyword("USING") || Current.IsKeyword("WITH")) throw MockApiException.NotSent($"{Current.Text.ToUpperInvariant()} clause");
            if (AcceptKeyword("WHERE")) query.Where = ParseCondition();
            if (Current.IsKeyword("WITH")) throw MockApiException.NotSent("WITH clause");
            if (AcceptKeyword("GROUP"))
            {
                ExpectKeyword("BY");
                if (Current.IsKeyword("ROLLUP") || Current.IsKeyword("CUBE")) throw MockApiException.NotSent($"GROUP BY {Current.Text.ToUpperInvariant()}");
                do
                {
                    query.GroupBy.Add(ParseValueExpr());
                } while (Accept(SoqlTokenKind.Comma));
            }
            if (AcceptKeyword("HAVING"))
            {
                if (query.GroupBy.Count == 0) throw MockApiException.Malformed("HAVING requires GROUP BY");
                query.Having = ParseCondition();
            }
            if (AcceptKeyword("ORDER"))
            {
                ExpectKeyword("BY");
                do
                {
                    var expr = ParseValueExpr();
                    var descending = false;
                    if (AcceptKeyword("DESC")) descending = true;
                    else AcceptKeyword("ASC");
                    bool? nullsFirst = null;
                    if (AcceptKeyword("NULLS"))
                    {
                        if (AcceptKeyword("FIRST")) nullsFirst = true;
                        else if (AcceptKeyword("LAST")) nullsFirst = false;
                        else throw Unexpected();
                    }
                    query.OrderBy.Add(new SoqlOrderItem { Expr = expr, Descending = descending, NullsFirst = nullsFirst });
                } while (Accept(SoqlTokenKind.Comma));
            }
            if (AcceptKeyword("LIMIT")) query.Limit = ParseNonNegativeInteger("LIMIT");
            if (AcceptKeyword("OFFSET")) query.Offset = ParseNonNegativeInteger("OFFSET");
            if (Current.IsKeyword("FOR") || Current.IsKeyword("UPDATE") || Current.IsKeyword("ALL"))
                throw MockApiException.NotSent($"{Current.Text.ToUpperInvariant()} clause");
            return query;
        }

        bool Accept(SoqlTokenKind kind)
        {
            if (Current.Kind != kind) return false;
            _index++;
            return true;
        }

        int ParseNonNegativeInteger(string clause)
        {
            var token = Expect(SoqlTokenKind.Number);
            var value = (decimal)token.Value!;
            if (value < 0 || value != decimal.Truncate(value) || token.Text.StartsWith('+') || value > int.MaxValue)
                throw MockApiException.Malformed($"{clause} must be a non-negative integer: {token.Text}");
            return (int)value;
        }

        void ParseSelectList(SoqlQuery query, bool isSubquery)
        {
            do
            {
                if (Current.Kind == SoqlTokenKind.LParen) throw MockApiException.NotSent("a child relationship subquery in SELECT");
                if (Current.IsKeyword("TYPEOF")) throw MockApiException.NotSent("TYPEOF");
                var expr = ParseValueExpr();
                if (expr is SoqlFunctionExpr { Name: "COUNT", Argument: null })
                {
                    if (query.Select.Count > 0 || Current.Kind == SoqlTokenKind.Comma || isSubquery)
                        throw MockApiException.Malformed("COUNT() must be the only element in the SELECT list");
                    query.IsCountQuery = true;
                    return;
                }
                string? alias = null;
                if (Current.Kind == SoqlTokenKind.Ident && !Reserved.Contains(Current.Text))
                {
                    alias = Next().Text;
                    if (alias.Contains('.')) throw MockApiException.Malformed($"unexpected token: '{alias}'");
                }
                query.Select.Add(new SoqlSelectItem { Expr = expr, Alias = alias });
            } while (Accept(SoqlTokenKind.Comma));
        }

        SoqlValueExpr ParseValueExpr()
        {
            var token = Current;
            if (token.Kind != SoqlTokenKind.Ident || Reserved.Contains(token.Text)) throw Unexpected();
            _index++;
            if (Current.Kind != SoqlTokenKind.LParen) return new SoqlFieldExpr { Path = token.Text, Position = token.Position };

            if (!Functions.Contains(token.Text)) throw MockApiException.NotSent($"the function {token.Text}()");
            var name = token.Text.ToUpperInvariant();
            _index++;
            if (Accept(SoqlTokenKind.RParen))
            {
                if (name != "COUNT") throw MockApiException.Malformed($"{name}() needs an argument");
                return new SoqlFunctionExpr { Name = name, Position = token.Position };
            }
            var argToken = Current;
            if (argToken.Kind != SoqlTokenKind.Ident || Reserved.Contains(argToken.Text)) throw Unexpected();
            _index++;
            if (Current.Kind == SoqlTokenKind.LParen) throw MockApiException.NotSent($"a nested function {argToken.Text}() in {name}()");
            Expect(SoqlTokenKind.RParen);
            return new SoqlFunctionExpr { Name = name, Argument = new SoqlFieldExpr { Path = argToken.Text, Position = argToken.Position }, Position = token.Position };
        }

        /// <summary>条件。同じ括弧の中で AND と OR を混ぜたら MALFORMED_QUERY (実物と同じ)。</summary>
        SoqlCondition ParseCondition()
        {
            var first = ParseTerm();
            if (!Current.IsKeyword("AND") && !Current.IsKeyword("OR")) return first;
            var isAnd = Current.IsKeyword("AND");
            var items = new List<SoqlCondition> { first };
            while (Current.IsKeyword("AND") || Current.IsKeyword("OR"))
            {
                if (Current.IsKeyword("AND") != isAnd)
                    throw MockApiException.Malformed($"unexpected token: '{Current.Text}' (AND and OR must not be mixed without parentheses)");
                _index++;
                items.Add(ParseTerm());
            }
            if (isAnd)
            {
                var and = new SoqlAnd();
                and.Items.AddRange(items);
                return and;
            }
            var or = new SoqlOr();
            or.Items.AddRange(items);
            return or;
        }

        SoqlCondition ParseTerm()
        {
            if (AcceptKeyword("NOT")) return new SoqlNot { Inner = ParseTerm() };
            if (Accept(SoqlTokenKind.LParen))
            {
                var inner = ParseCondition();
                Expect(SoqlTokenKind.RParen);
                return inner;
            }
            return ParseSimple();
        }

        SoqlCondition ParseSimple()
        {
            var left = ParseValueExpr();
            var token = Current;
            if (token.Kind == SoqlTokenKind.Operator)
            {
                _index++;
                return new SoqlComparison { Left = left, Operator = token.Text, Right = ParseLiteral() };
            }
            if (AcceptKeyword("LIKE"))
            {
                var pattern = ParseLiteral();
                if (pattern.Kind != SoqlLiteralKind.String) throw MockApiException.Malformed("LIKE needs a string literal");
                return new SoqlLike { Left = left, Pattern = pattern };
            }
            var not = false;
            if (AcceptKeyword("NOT"))
            {
                if (Current.IsKeyword("LIKE")) throw MockApiException.Malformed("unexpected token: 'LIKE' (write (NOT a LIKE '...'))");
                not = true;
                if (!Current.IsKeyword("IN")) throw Unexpected();
            }
            if (AcceptKeyword("IN"))
            {
                Expect(SoqlTokenKind.LParen);
                if (Current.IsKeyword("SELECT"))
                {
                    var sub = ParseQuery(isSubquery: true);
                    Expect(SoqlTokenKind.RParen);
                    return new SoqlSemiJoin { Left = left, Not = not, Subquery = sub };
                }
                var list = new SoqlIn { Left = left, Not = not };
                do
                {
                    list.Values.Add(ParseLiteral());
                } while (Accept(SoqlTokenKind.Comma));
                Expect(SoqlTokenKind.RParen);
                return list;
            }
            if (Current.IsKeyword("INCLUDES") || Current.IsKeyword("EXCLUDES")) throw MockApiException.NotSent(Current.Text.ToUpperInvariant());
            throw Unexpected();
        }

        SoqlLiteral ParseLiteral()
        {
            var token = Current;
            switch (token.Kind)
            {
                case SoqlTokenKind.String:
                    _index++;
                    return new SoqlLiteral { Kind = SoqlLiteralKind.String, Value = token.Value, Text = token.Text, LikeRegex = token.LikeRegex };
                case SoqlTokenKind.Number:
                    _index++;
                    return new SoqlLiteral { Kind = SoqlLiteralKind.Number, Value = token.Value, Text = token.Text };
                case SoqlTokenKind.Date:
                    _index++;
                    return new SoqlLiteral { Kind = SoqlLiteralKind.Date, Value = token.Value, Text = token.Text };
                case SoqlTokenKind.DateTime:
                    _index++;
                    return new SoqlLiteral { Kind = SoqlLiteralKind.DateTime, Value = token.Value, Text = token.Text };
                case SoqlTokenKind.Time:
                    _index++;
                    return new SoqlLiteral { Kind = SoqlLiteralKind.Time, Value = token.Value, Text = token.Text };
                case SoqlTokenKind.Ident:
                    if (token.IsKeyword("NULL")) { _index++; return new SoqlLiteral { Kind = SoqlLiteralKind.Null, Text = "null" }; }
                    if (token.IsKeyword("TRUE")) { _index++; return new SoqlLiteral { Kind = SoqlLiteralKind.Boolean, Value = true, Text = "true" }; }
                    if (token.IsKeyword("FALSE")) { _index++; return new SoqlLiteral { Kind = SoqlLiteralKind.Boolean, Value = false, Text = "false" }; }
                    // 引用符の無い文字・TODAY などの日付リテラル (コネクターは書かない)。断るのは列の型が分かる束縛のとき (INVALID_FIELD)
                    _index++;
                    return new SoqlLiteral { Kind = SoqlLiteralKind.Bare, Value = token.Text, Text = token.Text };
            }
            throw Unexpected();
        }
    }
}
