using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace ProjectTimeline.Tests;
public sealed partial class IndependentIsolatedFactProbes
{
    sealed partial class Wire : HttpMessageHandler
    {
        public readonly List<JsonNode> Requests = [];
        public string State = "Conflict", Attack = "", Claim = "Alice owns delivery in 2020.", Kind = "Entry";
        public string? Quote; public int Searches = 1; public string[] Queries = ["Alice"];
        public Guid Target; public bool Invalidate; public Func<Task>? BeforeFinal;
        public readonly List<Guid[]> Returned = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!; Requests.Add(body.DeepClone());
            var messages = body["messages"]!.AsArray(); var input = JsonNode.Parse(messages[1]!["content"]!.GetValue<string>())!; var candidate = input["candidate"]!;
            if (input["explanation"] is not null) return Final(Regenerate(input, candidate));
            var tools = messages.Where(x => x!["role"]!.GetValue<string>() == "tool").ToArray(); Returned.Clear();
            foreach (var tool in tools) { var payload = JsonNode.Parse(tool!["content"]!.GetValue<string>())!;
                if (payload["facts"] is JsonArray facts) Returned.Add(facts.Select(x => Guid.Parse(x!["id"]!.GetValue<string>())).ToArray()); }
            if (tools.Length < Searches)
            {
                var query = Queries[Math.Min(tools.Length, Queries.Length - 1)];
                var arguments = Attack == "binding" ? "{\"query\":42}" : JsonSerializer.Serialize(new { query, limit = 50 });
                return Envelope(new { role = "assistant", content = (string?)null, tool_calls = new[] {
                    new { id = "probe-" + tools.Length, type = "function", function = new { name = "search_accepted_facts", arguments } } } }, "tool_calls");
            }
            if (BeforeFinal is not null) await BeforeFinal();
            return Final(Decide(input, candidate));
        }
        static HttpResponseMessage Final(JsonObject result) => Envelope(new { role = "assistant", content = result.ToJsonString() }, "stop");
        static HttpResponseMessage Envelope(object message, string finish) => new(HttpStatusCode.OK) {
            Content = new StringContent(JsonSerializer.Serialize(new { id = "independent", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = finish, message } } }), Encoding.UTF8, "application/json") };
    }
}
