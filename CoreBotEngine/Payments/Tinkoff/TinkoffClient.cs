using CoreBotEngine.Messengers;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CoreBotEngine.Payments.Tinkoff
{
    /// <summary> Ответ API Т-Банка </summary>
    public class TinkoffResponse
    {
        public bool Success { get; init; }

        /// <summary> "0" — ок. "network" / "http" / "format" — ошибка на нашей стороне </summary>
        public string ErrorCode { get; init; } = "";

        public string Message { get; init; } = "";
        public string Details { get; init; } = "";

        /// <summary> NEW, FORM_SHOWED, AUTHORIZED, CONFIRMED, REJECTED, CANCELED, DEADLINE_EXPIRED … </summary>
        public string Status { get; init; } = "";

        public string PaymentId { get; init; } = "";
        public string PaymentUrl { get; init; } = "";

        public JsonNode? Raw { get; init; }

        public string Error => $"{ErrorCode} {Message} {Details}".Trim();
    }

    /// <summary>
    /// Клиент интернет-эквайринга Т-Банка v2: Init, GetState, Confirm, Cancel.
    /// Документация: https://www.tbank.ru/kassa/dev/payments/
    /// Исключений не бросает — смотри Success.
    /// </summary>
    public class TinkoffClient(IHttpClientFactory httpFactory, TinkoffSettings settings)
    {
        public const string HttpName = "tinkoff";

        private static readonly JsonSerializerOptions WriteOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public Task<TinkoffResponse> InitAsync(Dictionary<string, object?> parameters, CancellationToken ct = default)
            => CallAsync("Init", parameters, ct);

        public Task<TinkoffResponse> GetStateAsync(string paymentId, CancellationToken ct = default)
            => CallAsync("GetState", new() { ["PaymentId"] = paymentId }, ct);

        /// <summary> Списать деньги на двухстадийном терминале (статус AUTHORIZED) </summary>
        public Task<TinkoffResponse> ConfirmAsync(string paymentId, CancellationToken ct = default)
            => CallAsync("Confirm", new() { ["PaymentId"] = paymentId }, ct);

        /// <summary> Отменить платёж (неоплаченный — ссылка перестанет работать, оплаченный — возврат) </summary>
        public Task<TinkoffResponse> CancelAsync(string paymentId, CancellationToken ct = default)
            => CallAsync("Cancel", new() { ["PaymentId"] = paymentId }, ct);

        /// <summary>
        /// Подпись: параметры корневого уровня (без вложенных DATA/Receipt и без Token) + Password,
        /// сортировка по ключу, склейка значений, SHA-256 в hex.
        /// </summary>
        public string MakeToken(IReadOnlyDictionary<string, object?> parameters)
        {
            var data = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["Password"] = settings.Terminal.Password,
            };

            foreach (var (key, value) in parameters)
            {
                if (key == "Token" || value == null) continue;

                var str = value switch
                {
                    string s => s,
                    bool b => b ? "true" : "false",
                    IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                    _ => null, // вложенные объекты в подписи не участвуют
                };

                if (str != null) data[key] = str;
            }

            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(data.Values)));
            return Convert.ToHexStringLower(bytes);
        }

        private async Task<TinkoffResponse> CallAsync(string method, Dictionary<string, object?> parameters, CancellationToken ct)
        {
            var body = new Dictionary<string, object?> { ["TerminalKey"] = settings.Terminal.TerminalKey };
            foreach (var (k, v) in parameters) body[k] = v;
            body["Token"] = MakeToken(body);

            var url = settings.ApiUrl.TrimEnd('/') + "/" + method;
            var sw = Stopwatch.StartNew();

            try
            {
                var http = httpFactory.CreateClient(HttpName);
                using var resp = await http.PostAsync(url, JsonContent.Create(body, options: WriteOptions), ct);
                var raw = await resp.Content.ReadAsStringAsync(ct);

                JsonNode? node;
                try { node = JsonNode.Parse(raw); }
                catch (JsonException)
                {
                    Log.Warning("[Tinkoff] {Method} HTTP {Status}, not JSON: {Body}", method, (int)resp.StatusCode, Cut(raw, 300));
                    return Fail("http", $"HTTP {(int)resp.StatusCode}");
                }

                var result = new TinkoffResponse
                {
                    Success = node?["Success"]?.GetValueKind() == JsonValueKind.True,
                    ErrorCode = node?["ErrorCode"].Str() ?? "",
                    Message = node?["Message"].Str() ?? "",
                    Details = node?["Details"].Str() ?? "",
                    Status = node?["Status"].Str() ?? "",
                    PaymentId = node?["PaymentId"].Str() ?? "",
                    PaymentUrl = node?["PaymentURL"].Str() ?? "",
                    Raw = node,
                };

                if (result.Success)
                {
                    Log.Information("[Tinkoff] {Method} ok {Ms} ms: payment {PaymentId} {Status}",
                        method, sw.ElapsedMilliseconds, result.PaymentId, result.Status);

                    if (result.Status == "NEW")
                    {
                        Log.Information("[Tinkoff] TerminalKey: {TerminalKey}, mode: {Mode}", settings.Terminal.TerminalKey, settings.Mode);
                    }
                }
                else
                {
                    Log.Warning("[Tinkoff] {Method} failed: {Error}", method, result.Error);
                }

                return result;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Log.Warning("[Tinkoff] {Method} timeout", method);
                return Fail("network", "банк не ответил вовремя");
            }
            catch (HttpRequestException ex)
            {
                // сюда же попадает недоверенный сертификат (см. TinkoffCertificates)
                Log.Warning("[Tinkoff] {Method} network error: {Err} {Inner}", method, ex.Message, ex.InnerException?.Message);
                return Fail("network", "нет связи с банком");
            }
        }

        private static TinkoffResponse Fail(string code, string message) => new() { Success = false, ErrorCode = code, Message = message };

        private static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";
    }
}
