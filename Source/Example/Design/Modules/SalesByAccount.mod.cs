//商談を 取引先 × フェーズ でまとめ、金額の合計の多い 5 社を出す (Salesforce の GROUP BY で集計する)。
//2 つ目の軸を列にする (Show の第 2 引数 = 行にする軸の数)
void DetailLayoutDesign_OnAfterInitialization()
{
    var agg = new ModuleAggregator<Opportunity>();
    agg.GroupBy(e => e.Account);
    agg.GroupBy(e => e.StageName);
    var amount = agg.Sum(e => e.Amount);
    agg.OrderByMeasureDescending(amount);
    agg.Limit(5);
    Sales.Show(agg, 1);
}
