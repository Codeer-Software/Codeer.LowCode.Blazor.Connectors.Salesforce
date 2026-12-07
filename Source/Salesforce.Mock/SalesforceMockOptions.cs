namespace Salesforce.Mock
{
    /// <summary>
    /// 実物の挙動が資料から決まらない (調査回答で「不明」) ものの切り替え。
    /// コネクターはどちらの挙動でも同じ結果になる要求を出す約束なので、結合テストは既定と <see cref="Reversed"/> の 2 通りで流す。
    /// 既定は資料からいちばんありそうな側 (根拠は Docs/SalesforceMock.md)。
    /// </summary>
    public sealed class SalesforceMockOptions
    {
        /// <summary>
        /// 否定の条件 (<c>!=</c>・<c>NOT IN (値)</c>・<c>NOT ... LIKE</c>・<c>NOT (...)</c>) が、値が null の行 (親の無い行のドット記法の列を含む) を返すか。
        /// true = 2 値の論理 (null との比較は「合わない」で、否定すると「合う」)。false = SQL と同じ 3 値の論理 (null との比較は「不明」で、否定しても合わない)。
        /// <c>= null</c> / <c>!= null</c> はどちらでも同じ。既定 true。
        /// </summary>
        public bool NegationMatchesNull { get; set; } = true;

        /// <summary>反結合 <c>NOT IN (副照会)</c> が、左辺が null の行を返すか。既定 true。</summary>
        public bool AntiJoinMatchesNullLeft { get; set; } = true;

        /// <summary>親の無い行で、親への関係のキーを省くか (false なら <c>"Account": null</c>)。既定 false。</summary>
        public bool OmitNullParent { get; set; }

        /// <summary><c>SELECT COUNT()</c> の応答の <c>records</c> を null にするか (false なら <c>[]</c>)。既定 false。</summary>
        public bool CountRecordsNull { get; set; }

        /// <summary>GROUP BY の無い集計で、対象の行が無いとき 0 行を返すか (false なら 1 行: COUNT は 0・ほかは null)。既定 false。</summary>
        public bool EmptyAggregateReturnsNoRow { get; set; }

        /// <summary>datetime の値を <c>...000Z</c> で返すか (false なら <c>...000+0000</c>)。既定 false。</summary>
        public bool DateTimeSuffixZ { get; set; }

        /// <summary>
        /// 1 回の応答の行数 (既定 2000。1 以上)。超える分は <c>done</c> = false と <c>nextRecordsUrl</c> で返す。
        /// GROUP BY の照会はこの行数を超えるとエラー (<see cref="AggregateOverflowReturnsNotDone"/>)。
        /// </summary>
        public int SmallBatch { get; set; } = 2000;

        /// <summary>
        /// 親のドット記法の列の並びで、親の無い行が NULLS LAST を無視して先頭に来るか (資料に「明示した NULLS LAST も効かない」例がある)。
        /// 親はあるがその列が null の行には効かない (指定どおり)。既定 false (実物の Developer Edition では NULLS FIRST / LAST が効いた)。
        /// </summary>
        public bool NullsLastIgnoredOnParentField { get; set; }

        /// <summary>
        /// GROUP BY の照会の結果が 1 回の応答 (<see cref="SmallBatch"/>) を超えたとき、最初の分を <c>done</c> = false で返すか
        /// (続きをたどると 400 <c>EXCEEDED_ID_LIMIT</c>)。false なら最初から 400 <c>EXCEEDED_ID_LIMIT</c>。既定 false。
        /// </summary>
        public bool AggregateOverflowReturnsNotDone { get; set; }

        /// <summary>
        /// <c>If-Unmodified-Since</c> と比べる列を <c>SystemModstamp</c> にするか (false なら <c>LastModifiedDate</c>)。既定 false。
        /// </summary>
        public bool PreconditionUsesSystemModstamp { get; set; }

        /// <summary>
        /// double / currency / percent の列の絶対値が 1,000 万以上の値を、指数表記 (例 <c>1.39E8</c>) で返すか。既定 true (実物は 12345678901234.5 を 1.23456789012345E13 で返した)。
        /// </summary>
        public bool ExponentNumbers { get; set; } = true;

        /// <summary>
        /// GROUP BY が、大文字小文字を区別しない文字の項目の、大文字小文字だけ違う値を別のグループにするか (false なら WHERE の比較と同じ規則で 1 つのグループ)。
        /// Id・参照・caseSensitive の項目はどちらでも区別する。既定 true (実物は連携ユーザーのロケールで変わる: ja_JP では区別した・en_US では 1 つにまとめた)。
        /// </summary>
        public bool GroupByCaseSensitive { get; set; } = true;

        /// <summary>
        /// 親の無い行 (ドット記法のどこかの段の参照が空) で、親の項目の <c>!= null</c> と <c>!= 値</c> が合うか (「親が無いので比べる相手が無い = 等しくない」という評価)。
        /// false なら親の項目は null の値として扱う (<c>!= null</c> は合わない・<c>!= 値</c> は <see cref="NegationMatchesNull"/> のとおり)。既定 false。
        /// </summary>
        public bool NotEqualMatchesMissingParent { get; set; }

        /// <summary>既定と全部逆の切り替え (<see cref="SmallBatch"/> は 5)。</summary>
        public static SalesforceMockOptions Reversed() => new()
        {
            NegationMatchesNull = false,
            AntiJoinMatchesNullLeft = false,
            OmitNullParent = true,
            CountRecordsNull = true,
            EmptyAggregateReturnsNoRow = true,
            DateTimeSuffixZ = true,
            SmallBatch = 5,
            NullsLastIgnoredOnParentField = true,
            AggregateOverflowReturnsNotDone = true,
            PreconditionUsesSystemModstamp = true,
            ExponentNumbers = false,
            GroupByCaseSensitive = false,
            NotEqualMatchesMissingParent = true,
        };

        public SalesforceMockOptions Clone() => (SalesforceMockOptions)MemberwiseClone();
    }
}
