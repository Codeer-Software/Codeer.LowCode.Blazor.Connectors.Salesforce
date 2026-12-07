using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Script;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce
{
    /// <summary>
    /// Salesforce のファイルのフィールド。読んだ値 (ファイルの一覧) に、足すファイルと外す印を重ねて画面に出す。
    /// 変更が無ければ値は読んだ文字のまま (保存で送らない)。変更があれば、足すファイル (Base64) と外す関連付けの Id の JSON のオブジェクトにする。
    /// </summary>
    public class SalesforceFilesField(SalesforceFilesFieldDesign design) : FieldBase<SalesforceFilesFieldDesign>(design)
    {
        /// <summary>画面に出すファイル 1 つ。</summary>
        internal sealed class Entry
        {
            /// <summary>関連付けの Id。足すファイルと、読み直さない保存の直後の足したファイルには無い。</summary>
            public string? LinkId { get; init; }
            /// <summary>最新の版の Id (ダウンロードに使う)。</summary>
            public string? VersionId { get; init; }
            public string Name { get; init; } = string.Empty;
            public long? Size { get; init; }
            /// <summary>足すファイルの中身 (保存前)。null なら保存済みのファイル。</summary>
            public string? Base64 { get; init; }
            /// <summary>外す印 (保存済みのファイルだけ)。</summary>
            public bool Removed { get; set; }
            public bool IsAdded => Base64 != null;
        }

        SalesforceFilesFieldData _source = new();
        SalesforceFilesFieldData _current = new();
        List<Entry> _entries = new();
        bool _initialized;

        public override bool IsModified => !IgnoreModification && _source.Value != _current.Value;

        internal IReadOnlyList<Entry> Entries => _entries;

        [ScriptHide]
        public override FieldDataBase? GetData() => _current;

        [ScriptHide]
        public override FieldSubmitData GetSubmitData() => new() { FieldData = IsModified ? _current : null };

        [ScriptHide]
        public override async Task InitializeDataAsync(FieldDataBase? data)
        {
            await Task.CompletedTask;
            //最初の初期化がデータなしなら何もしない。2 回目以降のデータなし (読んだレコードに列のキーが無い = 値が null) は空にする
            var first = !_initialized;
            _initialized = true;
            if (data is not SalesforceFilesFieldData src)
            {
                if (first) return;
                _source = new();
                _current = new();
                _entries = new();
                return;
            }
            //値が送った変更 (読み直さない保存の後に、本体が送ったデータのまま初期化する。利用者がモジュールを読めない設定) なら、今の行に送った分を当てる
            //(AcceptChanges と同じ: 外したものを消し、足したものを保存済みの行にし、ほかの行は残す)。今の行が無い (新しいインスタンス) なら足した分だけになる。初期化なので変更は残さない
            if (ParseChanges(src.Value) is { } sent)
            {
                ApplySent(sent);
                _entries = _entries.Where(e => !e.IsAdded).ToList();
                foreach (var entry in _entries) entry.Removed = false;
                _current = _source.Clone();
                return;
            }
            _source = src;
            _current = src.Clone();
            _entries = ParseSaved(_source.Value);
        }

        //送って足したファイル → 保存済みの行: 中身を捨てて名前と大きさだけ (Id は読み直すまで分からないので、ダウンロード・外すはできない)
        static Entry ToSavedRow(Entry added) => new() { Name = added.Name, Size = added.Size };

        [ScriptHide]
        public override async Task SetDataAsync(FieldDataBase? data)
        {
            if (data == _current) return;
            SetCurrent(data as SalesforceFilesFieldData);
            ClearError();
            await InvokeOnDataChangedAsync();
        }

        [ScriptHide]
        public override async Task SetDataWithoutInteractionAsync(FieldDataBase? data)
        {
            await Task.CompletedTask;
            if (data == _current) return;
            SetCurrent(data as SalesforceFilesFieldData);
        }

        //値が変更 (JSON のオブジェクト) なら、保存済みの一覧に重ねる。それ以外 (一覧・空) は変更なしの一覧
        void SetCurrent(SalesforceFilesFieldData? data)
        {
            //新しいレコードに、読んだ一覧 (ほかのレコードのファイル) を入れても空として扱う (新しいレコードにはまだ何も付いていない。
            //スクリプトの InsertRows / AddRow で既存の行のデータを写したときに、付いていないファイルを保存済みとして出さない)
            if (Module is { IsNewData: true } && ParseNode(data?.Value) is JsonArray) data = null;
            _current = data?.Clone() ?? new();
            if (ParseChanges(_current.Value) is not { } changes)
            {
                _entries = ParseSaved(_current.Value);
                return;
            }
            var entries = ParseSaved(_source.Value);
            foreach (var entry in entries) entry.Removed = entry.LinkId != null && changes.Remove.Contains(entry.LinkId);
            entries.AddRange(changes.Add);
            _entries = entries;
        }

        /// <summary>
        /// 保存で送った分を保存した状態にする (読み直さない保存の後のため): 送って外したファイルを消し、送って足したファイルは中身を捨てて名前と大きさだけ残す
        /// (Id は読み直すまで分からないのでダウンロード・外すはできない)。送信の間に足した・印を付けた分は変更として残す
        /// (送った分まで残すと、次の保存で同じファイルがもう一度足される)。送って足したファイルを送信の間に取り消していたら、付いたので名前だけの行として足す。
        /// </summary>
        [ScriptHide]
        public override void AcceptChanges(SubmitAcceptInfo info)
        {
            if (!info.TryGetSubmittedData<SalesforceFilesFieldData>(this, out var submitted)) return;
            if (ParseChanges(submitted!.Value) is not { } sent) return;
            ApplySent(sent);
            //表示が変わる (未保存の印・取り消しのボタンが消える) ので描き直す。本体の軽い保存はほかのフィールドの描き直しを呼ばない
            NotifyStateChanged();
        }

        //今の行に、送った変更を保存済みとして当てる (AcceptChanges と、送った変更の値での初期化が使う)
        void ApplySent(ChangeSet sent)
        {
            var sentAdded = sent.Add.ToList();
            var entries = new List<Entry>();
            foreach (var entry in _entries)
            {
                if (entry.IsAdded)
                {
                    var index = sentAdded.FindIndex(e => e.Name == entry.Name && e.Base64 == entry.Base64);
                    if (0 <= index)
                    {
                        sentAdded.RemoveAt(index);
                        entries.Add(ToSavedRow(entry));
                        continue;
                    }
                }
                else if (entry.LinkId != null && sent.Remove.Contains(entry.LinkId))
                {
                    continue;
                }
                entries.Add(entry);
            }
            //送って足したが送信の間に画面で取り消したファイル: Salesforce には付いたので名前だけの行として出す
            entries.AddRange(sentAdded.Select(ToSavedRow));
            _entries = entries;
            _source = new SalesforceFilesFieldData { Value = SerializeSaved(entries.Where(e => !e.IsAdded)) };
            _current = new SalesforceFilesFieldData { Value = SerializeChanges(entries) ?? _source.Value };
        }

        [ScriptHide]
        public override async Task<bool> ValidateInput()
        {
            var tooLarge = _entries.FirstOrDefault(e => e.IsAdded && Design.MaxFileSizeBytes < (e.Size ?? 0));
            if (tooLarge != null)
            {
                SetError(TooLargeMessage(tooLarge.Name));
                return false;
            }
            if (Design.IsRequired && !_entries.Any(e => !e.Removed))
            {
                SetError(IsJapanese ? "ファイルを付けてください。" : "Attach a file.");
                return false;
            }
            return await base.ValidateInput();
        }

        /// <summary>足すファイルを入れる。空のファイル・上限を超えるファイルは入力エラーにして入れない (false)。</summary>
        internal async Task<bool> AddFileAsync(string name, byte[] content)
        {
            if (content.LongLength == 0)
            {
                SetError(EmptyMessage(name));
                return false;
            }
            if (Design.MaxFileSizeBytes < content.LongLength)
            {
                SetError(TooLargeMessage(name));
                return false;
            }
            ClearError();
            _entries.Add(new Entry { Name = name, Size = content.LongLength, Base64 = Convert.ToBase64String(content) });
            await ApplyEntriesAsync();
            return true;
        }

        /// <summary>空のファイルを選んだことを知らせる (中身を読まずに止めるとき)。</summary>
        internal void RejectEmpty(string name) => SetError(EmptyMessage(name));

        /// <summary>上限を超えたファイルを選んだことを知らせる (中身を読まずに止めるとき)。</summary>
        internal void RejectTooLarge(string name) => SetError(TooLargeMessage(name));

        /// <summary>一度に選べる数を超えたことを知らせる。</summary>
        internal void RejectTooMany(int max) => SetError(IsJapanese ? $"一度に選べるファイルは {max} 個までです。" : $"Up to {max} files can be selected at once.");

        /// <summary>足したファイルを取り消す。</summary>
        internal async Task RemoveAddedAsync(Entry entry)
        {
            if (!entry.IsAdded || !_entries.Remove(entry)) return;
            await ApplyEntriesAsync();
        }

        /// <summary>外す印を付けられるか (保存済みのファイルで関連付けの Id が分かるものだけ。読み直さない保存の直後の足したファイルは、読み直すまで外せない)。</summary>
        internal static bool CanRemove(Entry entry) => !entry.IsAdded && !string.IsNullOrEmpty(entry.LinkId);

        /// <summary>保存済みのファイルの外す印を付ける / 外す。</summary>
        internal async Task SetRemovedAsync(Entry entry, bool removed)
        {
            if (!CanRemove(entry) || entry.Removed == removed || !_entries.Contains(entry)) return;
            entry.Removed = removed;
            await ApplyEntriesAsync();
        }

        /// <summary>
        /// ダウンロードの URL (アプリのルートからの相対)。保存済みのレコードの、読んだときからあるファイルだけ (足したファイル・新しいレコードには無い)。
        /// </summary>
        internal string? GetDownloadUrl(Entry entry)
        {
            if (entry.IsAdded || string.IsNullOrEmpty(entry.VersionId) || Module.IsNewData) return null;
            var id = Module.GetIdText();
            if (string.IsNullOrEmpty(id)) return null;
            if (!ParseSaved(_source.Value).Any(e => string.Equals(e.VersionId, entry.VersionId, StringComparison.Ordinal))) return null;
            return SalesforceFilesFieldDesign.DownloadUrl +
                "?module=" + Uri.EscapeDataString(Module.Design.Name) +
                "&id=" + Uri.EscapeDataString(id) +
                "&field=" + Uri.EscapeDataString(Design.Name) +
                "&versionId=" + Uri.EscapeDataString(entry.VersionId);
        }

        async Task ApplyEntriesAsync()
        {
            //足すものも外すものも無ければ、読んだ値に戻す (変更なし = 保存で送らない)
            _current = new SalesforceFilesFieldData { Value = SerializeChanges(_entries) ?? _source.Value };
            await InvokeOnDataChangedAsync();
        }

        async Task InvokeOnDataChangedAsync()
        {
            if (Module.IsInitializing) return;
            await Module.ExecuteScriptAsync(Design.OnDataChanged);
            await NotifyDataChangedAsync();
        }

        sealed record ChangeSet(List<Entry> Add, HashSet<string> Remove);

        static JsonNode? ParseNode(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            try
            {
                return JsonNode.Parse(value);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        //読んだ値 (一覧): [{"LinkId","VersionId","Name","Size"}]
        static List<Entry> ParseSaved(string? value)
        {
            var list = new List<Entry>();
            if (ParseNode(value) is not JsonArray array) return list;
            foreach (var item in array.OfType<JsonObject>())
            {
                list.Add(new Entry
                {
                    LinkId = NullIfEmpty(GetString(item, "LinkId")),
                    VersionId = NullIfEmpty(GetString(item, "VersionId")),
                    Name = GetString(item, "Name") ?? string.Empty,
                    Size = item["Size"] is JsonValue s && s.TryGetValue<long>(out var size) ? size : null,
                });
            }
            return list;
        }

        //送る値 (変更): {"Add":[{"Name","Base64"}],"Remove":["LinkId"]}。オブジェクトでなければ null
        static ChangeSet? ParseChanges(string? value)
        {
            if (ParseNode(value) is not JsonObject root) return null;
            var add = new List<Entry>();
            if (root["Add"] is JsonArray files)
            {
                foreach (var item in files.OfType<JsonObject>())
                {
                    if (GetString(item, "Base64") is not { } base64) continue;
                    add.Add(new Entry { Name = GetString(item, "Name") ?? string.Empty, Base64 = base64, Size = Base64Length(base64) });
                }
            }
            var remove = new HashSet<string>(StringComparer.Ordinal);
            if (root["Remove"] is JsonArray links)
            {
                foreach (var link in links)
                {
                    if (link is JsonValue v && v.TryGetValue<string>(out var linkId) && linkId.Length != 0) remove.Add(linkId);
                }
            }
            return new ChangeSet(add, remove);
        }

        static string SerializeSaved(IEnumerable<Entry> entries)
        {
            var array = new JsonArray();
            foreach (var e in entries)
            {
                var item = new JsonObject();
                if (e.LinkId != null) item["LinkId"] = e.LinkId;
                if (e.VersionId != null) item["VersionId"] = e.VersionId;
                item["Name"] = e.Name;
                if (e.Size != null) item["Size"] = e.Size;
                array.Add(item);
            }
            return array.ToJsonString();
        }

        //Base64 の + などを \uXXXX にしない (値の文字が膨らまないように。HTML に埋める文字ではない)
        static readonly JsonWriterOptions ChangesWriterOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        //足すものも外すものも無ければ null
        static string? SerializeChanges(IEnumerable<Entry> entries)
        {
            var add = new JsonArray();
            var remove = new JsonArray();
            foreach (var e in entries)
            {
                if (e.IsAdded) add.Add(new JsonObject { ["Name"] = e.Name, ["Base64"] = e.Base64 });
                else if (e.Removed && e.LinkId != null) remove.Add(e.LinkId);
            }
            if (add.Count == 0 && remove.Count == 0) return null;
            var root = new JsonObject();
            if (add.Count != 0) root["Add"] = add;
            if (remove.Count != 0) root["Remove"] = remove;
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, ChangesWriterOptions)) root.WriteTo(writer);
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        static string? GetString(JsonObject item, string name)
            => item[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        static string? NullIfEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

        static long Base64Length(string base64)
            => base64.Length / 4 * 3 - (base64.EndsWith("==", StringComparison.Ordinal) ? 2 : base64.EndsWith('=') ? 1 : 0);

        internal static bool IsJapanese => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

        string TooLargeMessage(string name)
            => IsJapanese
                ? $"「{name}」は {Design.MaxFileSizeMB} MB を超えています。"
                : $"'{name}' exceeds {Design.MaxFileSizeMB} MB.";

        static string EmptyMessage(string name)
            => IsJapanese
                ? $"「{name}」は空のファイルです。"
                : $"'{name}' is an empty file.";
    }
}
