using System.Text.Json.Nodes;

namespace ProjectTimeline.Tests;

/// <summary>Defines the synthetic regeneration and decision payloads used by the reconciliation probes.</summary>
public sealed partial class IndependentIsolatedFactProbes
{
    /// <summary>Builds final wire payloads from the request and the configured fixture controls.</summary>
    sealed partial class Wire
    {
        /// <summary>Builds revised candidate evidence, with optional quote or identity mismatches.</summary>
        JsonObject Regenerate(JsonNode input, JsonNode candidate)
        {
            JsonObject result = new()
            {
                ["inputId"] = input["inputId"]!.DeepClone(),
                ["candidateId"] = candidate["id"]!.DeepClone(),
                ["fact"] = new JsonObject
                {
                    ["claim"] = Claim,
                    ["entityKey"] = "alice",
                    ["entityType"] = "Person",
                    ["sourceQuote"] = Quote ?? candidate["sourceQuote"]!.GetValue<string>(),
                    ["sourceKind"] = Kind
                }
            };
            if (Attack == "quote")
                result["fact"]!["sourceQuote"] = "NEVER PRESENT IN ANY AUTHENTIC SOURCE";
            if (Attack == "identity")
                result["candidateId"] = Guid.NewGuid().ToString("D");

            return result;
        }

        /// <summary>Builds the configured decision and can explicitly cite or duplicate a selected evidence ID.</summary>
        JsonObject Decide(JsonNode input, JsonNode candidate)
        {
            var selected = Target == Guid.Empty ? Returned.SelectMany(x => x).FirstOrDefault() : Target;
            JsonObject result = new()
            {
                ["inputId"] = input["inputId"]!.DeepClone(),
                ["candidateId"] = candidate["id"]!.DeepClone(),
                ["state"] = State,
                ["reason"] = State == "Conflict" ? "Scope remains uncertain." : null,
                ["relatedIds"] = State == "Conflict" && selected != Guid.Empty ? new JsonArray(selected.ToString("D")) : new JsonArray(),
                ["invalidations"] = Invalidate
                    ? new JsonArray(new JsonObject { ["factId"] = selected.ToString("D"), ["reason"] = "Replaced for 2020." })
                    : new JsonArray()
            };
            if (Attack == "duplicate")
                result["relatedIds"] = new JsonArray(selected.ToString("D"), selected.ToString("D"));

            return result;
        }
    }
}
