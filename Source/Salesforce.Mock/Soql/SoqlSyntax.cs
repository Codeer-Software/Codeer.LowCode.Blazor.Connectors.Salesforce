namespace Salesforce.Mock.Soql
{
    /// <summary>リテラルの種類。</summary>
    enum SoqlLiteralKind { String, Number, Boolean, Null, Date, DateTime, Time, /** 引用符の無い語 (受け付けない。列の型が分かったところで断る) */ Bare }

    /// <summary>
    /// リテラル。Value は String = 戻した文字・Number = decimal・Boolean = bool・Date = DateOnly・DateTime = DateTime (UTC)・Time = TimeOnly。
    /// 文字のときは LIKE のための正規表現 (エスケープした % _ を文字として、そうでないものをワイルドカードとして) も持つ。
    /// </summary>
    sealed class SoqlLiteral
    {
        public SoqlLiteralKind Kind { get; init; }
        public object? Value { get; init; }
        public string Text { get; init; } = string.Empty;
        public string? LikeRegex { get; init; }
    }

    abstract class SoqlValueExpr
    {
        public int Position { get; init; }
    }

    /// <summary>列 (ドット記法を含む。例 Account.Owner.Name)。</summary>
    sealed class SoqlFieldExpr : SoqlValueExpr
    {
        public string Path { get; init; } = string.Empty;
        public override string ToString() => Path;
    }

    /// <summary>関数 (大文字の名前)。COUNT() は Argument が null。</summary>
    sealed class SoqlFunctionExpr : SoqlValueExpr
    {
        public string Name { get; init; } = string.Empty;
        public SoqlFieldExpr? Argument { get; init; }
        public bool IsAggregate => Name is "COUNT" or "COUNT_DISTINCT" or "SUM" or "AVG" or "MIN" or "MAX";
        public override string ToString() => $"{Name}({Argument?.Path})";
    }

    sealed class SoqlSelectItem
    {
        public SoqlValueExpr Expr { get; init; } = null!;
        public string? Alias { get; init; }
    }

    sealed class SoqlOrderItem
    {
        public SoqlValueExpr Expr { get; init; } = null!;
        public bool Descending { get; init; }
        /// <summary>NULLS FIRST = true・NULLS LAST = false・書いていない = null。</summary>
        public bool? NullsFirst { get; init; }
    }

    abstract class SoqlCondition { }

    sealed class SoqlAnd : SoqlCondition
    {
        public List<SoqlCondition> Items { get; } = new();
    }

    sealed class SoqlOr : SoqlCondition
    {
        public List<SoqlCondition> Items { get; } = new();
    }

    sealed class SoqlNot : SoqlCondition
    {
        public SoqlCondition Inner { get; init; } = null!;
    }

    /// <summary>= != &lt; &lt;= &gt; &gt;=。</summary>
    sealed class SoqlComparison : SoqlCondition
    {
        public SoqlValueExpr Left { get; init; } = null!;
        public string Operator { get; init; } = "=";
        public SoqlLiteral Right { get; init; } = null!;
    }

    sealed class SoqlLike : SoqlCondition
    {
        public SoqlValueExpr Left { get; init; } = null!;
        public SoqlLiteral Pattern { get; init; } = null!;
    }

    /// <summary>IN / NOT IN (値の並び)。</summary>
    sealed class SoqlIn : SoqlCondition
    {
        public SoqlValueExpr Left { get; init; } = null!;
        public bool Not { get; init; }
        public List<SoqlLiteral> Values { get; } = new();
    }

    /// <summary>半結合 / 反結合 (IN / NOT IN (SELECT ...))。</summary>
    sealed class SoqlSemiJoin : SoqlCondition
    {
        public SoqlValueExpr Left { get; init; } = null!;
        public bool Not { get; init; }
        public SoqlQuery Subquery { get; init; } = null!;
    }

    sealed class SoqlQuery
    {
        public List<SoqlSelectItem> Select { get; } = new();
        /// <summary>SELECT COUNT() (件数だけ)。</summary>
        public bool IsCountQuery { get; set; }
        public string From { get; set; } = string.Empty;
        public SoqlCondition? Where { get; set; }
        public List<SoqlValueExpr> GroupBy { get; } = new();
        public SoqlCondition? Having { get; set; }
        public List<SoqlOrderItem> OrderBy { get; } = new();
        public int? Limit { get; set; }
        public int? Offset { get; set; }
    }
}
