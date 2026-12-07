using System.Text.Json;

namespace Salesforce.Mock
{
    public sealed partial class MockSalesforce
    {
        /// <summary>
        /// 呼び出し可能なアクション (POST actions/custom/flow/{名前}・actions/custom/apex/{名前})。決まった名前の動作だけを持つ:
        /// <list type="bullet">
        /// <item>flow/Echo: inputs の要素の項目をそのまま outputValues に返す</item>
        /// <item>flow/Stamp: inputs の要素の項目を outputValues に返す。文字の値には末尾に " (done)" を付ける (入力と違う値が返る = 入出力の変数の書き戻しを確かめる)</item>
        /// <item>flow/CountAccounts: 取引先の数を outputValues の Count に返す。入力 Industry に値があれば、業種がそれと同じ行だけ (大文字小文字を区別しない)</item>
        /// <item>flow/Fail: 400 で isSuccess false の結果 (errors[0] は FLOW_ELEMENT_ERROR)</item>
        /// <item>apex/Greeting: 入力 name から "Hello, {name}" を outputValues の output に返す</item>
        /// </list>
        /// 成功は 200 で結果の配列 (要素 1 つ)。フローの outputValues には Flow__InterviewGuid と Flow__InterviewStatus も入る。
        /// 無い名前は 400 で isSuccess false の結果 (errors[0] は MISSING_RECORD "Action name not found: 名前"。実物の Developer Edition の応答と同じ)。
        /// 本文は {"inputs":[{...}]} で要素は 1 つ (コネクターは 1 回に 1 つだけ送る。ほかの形は 400 MALFORMED_QUERY)。データは変えない。
        /// </summary>
        MockResponse InvokeAction(MockRequest request, string type, string name)
        {
            if (request.Method != "POST") return MethodNotAllowed(request.Method, "POST");
            var known = (type, name) switch
            {
                ("flow", "Echo" or "Stamp" or "CountAccounts" or "Fail") => true,
                ("apex", "Greeting") => true,
                _ => false,
            };
            var sortOrder = type == "apex" ? 0 : -1;
            if (!known)
            {
                return Json(400, w => WriteActionResult(w, name, sortOrder, false, null, ew =>
                {
                    ew.WriteStartObject();
                    ew.WriteString("statusCode", "MISSING_RECORD");
                    ew.WriteString("message", "Action name not found: " + name);
                    ew.WriteStartArray("fields");
                    ew.WriteEndArray();
                    ew.WriteEndObject();
                }));
            }

            CheckJsonContentType(request);
            using var document = ParseBody(request);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any(e => e.Name != "inputs") || !root.TryGetProperty("inputs", out var inputs) ||
                inputs.ValueKind != JsonValueKind.Array || inputs.GetArrayLength() != 1 || inputs[0].ValueKind != JsonValueKind.Object)
                throw MockApiException.NotSent("an action request body other than {\"inputs\":[{...}]} with one element");
            var input = inputs[0];

            if (name == "Fail")
            {
                return Json(400, w => WriteActionResult(w, name, sortOrder, false, null, ew =>
                {
                    ew.WriteStartObject();
                    ew.WriteString("statusCode", "FLOW_ELEMENT_ERROR");
                    ew.WriteString("message", "An error occurred at element MyDecision (Decision).");
                    ew.WriteStartArray("fields");
                    ew.WriteEndArray();
                    ew.WriteEndObject();
                }));
            }

            Action<Utf8JsonWriter> outputs = name switch
            {
                "Echo" => w =>
                {
                    foreach (var p in input.EnumerateObject()) p.WriteTo(w);
                },
                "Stamp" => w =>
                {
                    foreach (var p in input.EnumerateObject())
                    {
                        if (p.Value.ValueKind == JsonValueKind.String) w.WriteString(p.Name, p.Value.GetString() + " (done)");
                        else p.WriteTo(w);
                    }
                },
                "CountAccounts" => w => w.WriteNumber("Count", CountAccounts(input)),
                _ => w => w.WriteString("output", "Hello, " + (input.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : string.Empty)),
            };
            return Json(200, w => WriteActionResult(w, name, sortOrder, true, ow =>
            {
                outputs(ow);
                if (type == "flow")
                {
                    ow.WriteString("Flow__InterviewGuid", "mock-interview-guid");
                    ow.WriteString("Flow__InterviewStatus", "Finished");
                }
            }, null));
        }

        int CountAccounts(JsonElement input)
        {
            var account = _store.GetObject("Account");
            var industry = input.TryGetProperty("Industry", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
            if (industry == null) return _store.Rows(account).Count;
            var field = account.FindField("Industry")!;
            return _store.Rows(account).Count(e => _store.GetValue(e, field) is string s && string.Equals(s, industry, StringComparison.OrdinalIgnoreCase));
        }

        //アクションの結果の配列 (要素 1 つ)。項目は公式の例と同じ並び
        static void WriteActionResult(Utf8JsonWriter w, string name, int sortOrder, bool isSuccess, Action<Utf8JsonWriter>? outputValues, Action<Utf8JsonWriter>? error)
        {
            w.WriteStartArray();
            w.WriteStartObject();
            w.WriteString("actionName", name);
            if (error == null) w.WriteNull("errors");
            else
            {
                w.WriteStartArray("errors");
                error(w);
                w.WriteEndArray();
            }
            w.WriteNull("invocationId");
            w.WriteBoolean("isSuccess", isSuccess);
            w.WriteNull("outcome");
            if (outputValues == null) w.WriteNull("outputValues");
            else
            {
                w.WriteStartObject("outputValues");
                outputValues(w);
                w.WriteEndObject();
            }
            w.WriteNumber("sortOrder", sortOrder);
            w.WriteNumber("version", 1);
            w.WriteEndObject();
            w.WriteEndArray();
        }
    }
}
