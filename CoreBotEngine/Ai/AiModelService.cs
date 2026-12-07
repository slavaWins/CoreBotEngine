using CoreBotEngine.Messengers;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;

namespace CoreBotEngine.Ai
{
    /// <summary> Секция Bot:Ai. Env: Bot__Ai__ApiKey, Bot__Ai__Model, Bot__Ai__FastModel </summary>
    public class AiSettings
    {
        /// <summary> Ключ proxyapi.ru (sk-...) </summary>
        public string ApiKey { get; set; } = "";

        /// <summary> OpenAI-совместимый API </summary>
        public string BaseUrl { get; set; } = "https://api.proxyapi.ru/v1";

        /// <summary> Модель по умолчанию — дешёвая, для простых задач </summary>
        public string Model { get; set; } = "openai/gpt-5-mini";

        /// <summary>
        /// Вторая модель — дешевле и быстрее. Для валидаций и модерации (ContentModerationService),
        /// вызывается через MakeFastRaw / MakeFastWithFormat. Пусто — используется Model
        /// </summary>
        public string FastModel { get; set; } = "openai/gpt-5-nano";

        /// <summary>
        /// reasoning_effort для FastModel: minimal / low / medium / high. Для gpt-5* "minimal" — самый быстрый ответ.
        /// Пусто — параметр не отправляется (нужно для моделей без reasoning, например gpt-4.1-nano)
        /// </summary>
        public string FastReasoningEffort { get; set; } = "minimal";

        /// <summary> gpt-5 — "думающая" модель, ответ бывает 10–30 секунд </summary>
        public int TimeoutSeconds { get; set; } = 90;
    }

    /// <summary> Результат запроса к AI. IsSuccess = false — сеть, лимиты, кривой формат и т.п. (Error — для логов) </summary>
    public class AiResponse<T>
    {
        public bool IsSuccess { get; init; }
        public T? Value { get; init; }
        public string? Error { get; init; }

        /// <summary> Сырой текст ответа модели (для отладки) </summary>
        public string? Raw { get; init; }

        public static AiResponse<T> Ok(T value, string? raw = null) => new() { IsSuccess = true, Value = value, Raw = raw };
        public static AiResponse<T> Fail(string error, string? raw = null) => new() { IsSuccess = false, Error = error, Raw = raw };
    }

    /// <summary>
    /// Запросы к LLM через proxyapi.ru (OpenAI chat completions).
    ///   var r = await ai.MakeRaw("Придумай имя коту");
    ///   var r = await ai.MakeWithFormat&lt;MyContract&gt;("Оцени имя: Барсик");
    /// Всегда проверяй r.IsSuccess.
    /// </summary>
    public class AiModelService(IHttpClientFactory httpFactory, AiSettings settings)
    {
        public const string HttpName = "ai";

        private static readonly JsonSerializerOptions WriteOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
        };

        public bool IsEnabled => !string.IsNullOrWhiteSpace(settings.ApiKey);

        /// <summary> Имя быстрой модели (FastModel или основная, если не задана) </summary>
        public string FastModelName => string.IsNullOrWhiteSpace(settings.FastModel) ? settings.Model : settings.FastModel;

        private string? FastEffort => string.IsNullOrWhiteSpace(settings.FastModel) || string.IsNullOrWhiteSpace(settings.FastReasoningEffort)
            ? null
            : settings.FastReasoningEffort.Trim();

        /// <summary> Просто текст в — текст из </summary>
        public Task<AiResponse<string>> MakeRaw(string prompt, string? systemPrompt = null, string? model = null, CancellationToken ct = default)
            => CompleteAsync(systemPrompt, prompt, model, jsonMode: false, reasoningEffort: null, ct);

        /// <summary> MakeRaw на быстрой дешёвой модели (Bot:Ai:FastModel) </summary>
        public Task<AiResponse<string>> MakeFastRaw(string prompt, string? systemPrompt = null, CancellationToken ct = default)
            => CompleteAsync(systemPrompt, prompt, FastModelName, jsonMode: false, FastEffort, ct);

        /// <summary> MakeWithFormat на быстрой дешёвой модели (Bot:Ai:FastModel) — для проверок и валидаций </summary>
        public Task<AiResponse<T>> MakeFastWithFormat<T>(string prompt, string? instructions = null, CancellationToken ct = default)
            where T : class
            => MakeWithFormatCore<T>(prompt, instructions, FastModelName, FastEffort, ct);

        /// <summary>
        /// Ответ в виде твоего класса-контракта. Схема строится из свойств класса,
        /// [Description("...")] на свойствах — подсказка модели, что туда писать.
        /// </summary>
        public Task<AiResponse<T>> MakeWithFormat<T>(string prompt, string? instructions = null, string? model = null, CancellationToken ct = default)
            where T : class
            => MakeWithFormatCore<T>(prompt, instructions, model, reasoningEffort: null, ct);

        private async Task<AiResponse<T>> MakeWithFormatCore<T>(string prompt, string? instructions, string? model, string? reasoningEffort, CancellationToken ct)
            where T : class
        {
            var system = (string.IsNullOrWhiteSpace(instructions) ? "" : instructions.Trim() + "\n\n")
                + "Ответь строго одним JSON-объектом, без пояснений и без markdown. JSON-схема ответа:\n"
                + AiJsonSchema.For<T>();

            var raw = await CompleteAsync(system, prompt, model, jsonMode: true, reasoningEffort, ct);
            if (!raw.IsSuccess) return AiResponse<T>.Fail(raw.Error ?? "unknown", raw.Raw);

            var json = ExtractJson(raw.Value!);

            try
            {
                var value = JsonSerializer.Deserialize<T>(json, ReadOptions);
                return value != null
                    ? AiResponse<T>.Ok(value, raw.Value)
                    : AiResponse<T>.Fail("AI вернул пустой JSON", raw.Value);
            }
            catch (JsonException ex)
            {
                Log.Warning("[AI] bad format for {Type}: {Err}. Raw: {Raw}", typeof(T).Name, ex.Message, Cut(raw.Value!, 500));
                return AiResponse<T>.Fail("AI ответил не в том формате", raw.Value);
            }
        }

        private async Task<AiResponse<string>> CompleteAsync(string? system, string prompt, string? model, bool jsonMode, string? reasoningEffort, CancellationToken ct)
        {
            if (!IsEnabled) return AiResponse<string>.Fail("AI не настроен: нет Bot:Ai:ApiKey");

            var messages = new List<object>();
            if (!string.IsNullOrWhiteSpace(system)) messages.Add(new { role = "system", content = system });
            messages.Add(new { role = "user", content = prompt });

            var body = new Dictionary<string, object?>
            {
                ["model"] = string.IsNullOrWhiteSpace(model) ? settings.Model : model,
                ["messages"] = messages,
            };
            if (jsonMode) body["response_format"] = new { type = "json_object" };
            if (!string.IsNullOrWhiteSpace(reasoningEffort)) body["reasoning_effort"] = reasoningEffort;

            using var request = new HttpRequestMessage(HttpMethod.Post, settings.BaseUrl.TrimEnd('/') + "/chat/completions")
            {
                Content = JsonContent.Create(body, options: WriteOptions),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);

            var sw = Stopwatch.StartNew();

            try
            {
                var http = httpFactory.CreateClient(HttpName);
                using var resp = await http.SendAsync(request, ct);
                var raw = await resp.Content.ReadAsStringAsync(ct);

                if (!resp.IsSuccessStatusCode)
                {
                    Log.Warning("[AI] HTTP {Status}: {Body}", (int)resp.StatusCode, Cut(raw, 500));
                    return AiResponse<string>.Fail($"AI API HTTP {(int)resp.StatusCode}", raw);
                }

                var node = JsonNode.Parse(raw);
                var content = node?["choices"]?[0]?["message"]?["content"].Str();

                Log.Information("[AI] {Model} {Ms} ms, tokens in/out: {In}/{Out}",
                    node?["model"].Str() ?? settings.Model, sw.ElapsedMilliseconds,
                    node?["usage"]?["prompt_tokens"].Str(), node?["usage"]?["completion_tokens"].Str());

                return string.IsNullOrWhiteSpace(content)
                    ? AiResponse<string>.Fail("AI вернул пустой ответ", raw)
                    : AiResponse<string>.Ok(content.Trim(), raw);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Log.Warning("[AI] timeout after {Ms} ms", sw.ElapsedMilliseconds);
                return AiResponse<string>.Fail("AI не ответил вовремя");
            }
            catch (HttpRequestException ex)
            {
                Log.Warning("[AI] network error: {Err}", ex.Message);
                return AiResponse<string>.Fail("Нет связи с AI");
            }
            catch (JsonException ex)
            {
                Log.Warning("[AI] bad API response: {Err}", ex.Message);
                return AiResponse<string>.Fail("Непонятный ответ AI API");
            }
        }

        /// <summary> Модель иногда оборачивает JSON в ```json ... ``` или пишет текст вокруг </summary>
        private static string ExtractJson(string text)
        {
            var start = text.IndexOf('{');
            var end = text.LastIndexOf('}');
            return start >= 0 && end > start ? text[start..(end + 1)] : text;
        }

        private static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";
    }

    /// <summary> JSON-схема класса-контракта для промпта (с описаниями из [Description]) </summary>
    public static class AiJsonSchema
    {
        private static readonly ConcurrentDictionary<Type, string> Cache = new();

        public static string For<T>() => For(typeof(T));

        public static string For(Type type) => Cache.GetOrAdd(type, t =>
        {
            var options = new JsonSerializerOptions(JsonSerializerOptions.Default);

            var exporterOptions = new JsonSchemaExporterOptions
            {
                TreatNullObliviousAsNonNullable = true,
                TransformSchemaNode = (ctx, node) =>
                {
                    ICustomAttributeProvider? provider = ctx.PropertyInfo?.AttributeProvider;
                    provider ??= ctx.TypeInfo.Type;

                    var description = provider
                        .GetCustomAttributes(typeof(DescriptionAttribute), true)
                        .OfType<DescriptionAttribute>()
                        .FirstOrDefault();

                    if (description != null && node is JsonObject obj) obj["description"] = description.Description;
                    return node;
                },
            };

            return options.GetJsonSchemaAsNode(t, exporterOptions).ToJsonString(new JsonSerializerOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
        });
    }
}
