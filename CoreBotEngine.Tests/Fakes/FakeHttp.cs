using System.Net;
using System.Text;

namespace CoreBotEngine.Tests
{
    /// <summary> Вместо сети: запоминает запросы и отвечает тем, что вернёт respond(последний кусок url) </summary>
    public class FakeHttp(Func<string, string> respond, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler, IHttpClientFactory
    {
        public List<(string Method, string Body)> Calls { get; } = new();

        public IEnumerable<string> Methods => Calls.Select(x => x.Method);

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var method = request.RequestUri!.Segments[^1].Trim('/');
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add((method, body));

            return new HttpResponseMessage(status)
            {
                Content = new StringContent(respond(method), Encoding.UTF8, "application/json"),
            };
        }

        /// <summary> Сети нет: любой запрос падает </summary>
        public static FakeHttp Broken() => new(_ => throw new HttpRequestException("нет сети"));
    }
}
