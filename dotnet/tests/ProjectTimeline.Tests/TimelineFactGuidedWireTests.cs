using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests the closed guided review wire contract, literal round-trips, and native admission and measurement.</summary>
public sealed class TimelineFactGuidedWireTests
{
    private static readonly Guid Session = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Fact = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Output = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Owner = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly TimelineFactGuidedCandidateId Candidate = new(Fact, Output, Owner);

    /// <summary>Combines escaped text, a surrogate pair, and distinct Unicode spellings to expose normalization.</summary>
    private const string Literal = "  Bob says \"ship 🚀\".\r\nCafe\u0301 ≠ Café  ";

    /// <summary>Builds the appropriate identity fields for a virtual or historical target.</summary>
    private static TimelineFactGuidedWireTarget Target(bool virtualTarget) => virtualTarget
        ? new("Virtual", null, null, Session, Output)
        : new("Historical", Fact, "original-fingerprint", null, null);

    /// <summary>Builds one origin using the namespace-specific source or guided answer binding.</summary>
    private static TimelineFactGuidedWireOrigin Origin(string ns, string quote = Literal) => new(ns,
        ns == "GUIDED" ? null : new(Candidate, "carrying-fingerprint", "original-passage", ns == "Imported" ? "Answer" : "Content",
            ns == "Imported" ? "imported:original-generation/answer/question/hash" : null),
        ns == "GUIDED" ? new("GUIDED", Owner, Session, Candidate, 2, Fact, Output) : null,
        7, quote.Length, quote);

    /// <summary>Creates a complete reply with repeated origins, one question, and a nonzero cause index.</summary>
    private static TimelineFactGuidedReviewResult Result(bool virtualTarget = false)
    {
        var target = Target(virtualTarget);
        TimelineFactGuidedWireOrigin[] origins = [Origin("Current"), Origin("Original"), Origin("Imported"), Origin("GUIDED"), Origin("Imported")];
        return new(
            [new("Unrelated original claim", "same-key", "Event", "Unrelated original quote", []),
             new(Literal, "same-key", "Event", Literal, origins)],
            [new(target, "  Original reason: \"replace\"\n", 1)],
            [new("  Who said \"ship\"?\r\n", " Original ambiguity ")],
            [new(target, 1, "Prior literal claim", "Prior literal quote", [Origin("Original", "Prior literal quote")],
                Literal, Literal, "ExplicitSupersession", true, "original scope", "  Both original claims: \"compare\"\n")]);
    }

    /// <summary>Serializes the fixture using the production contract's JSON options.</summary>
    private static string Wire(bool virtualTarget = false) => JsonSerializer.Serialize(Result(virtualTarget), TimelineFactGuidedReviewContract.Json);

    /// <summary>Parses the compact historical tuple from the string alternative declared by the schema.</summary>
    [Fact]
    public void Historical_origin_contract_compact_codec_parses_the_direct_string_branch()
    {
        var root = JsonNode.Parse(Wire())!;
        var tuple = JsonSerializer.Serialize(new object[] { Owner, "exact/opaque-passage", 0, 3, "abc" });
        At(root, "additions.1.origins")[0] = tuple;
        var parsed = TimelineFactGuidedReviewContract.Parse(root.ToJsonString());
        Assert.Equal("Historical", parsed.Additions[1].Origins[0].Namespace);
        Assert.Equal("abc", parsed.Additions[1].Origins[0].Quote);
        var branch = TimelineFactGuidedReviewContract.Schema.GetProperty("properties").GetProperty("additions")
            .GetProperty("items").GetProperty("properties").GetProperty("origins").GetProperty("items").GetProperty("anyOf")[2];
        Assert.Equal("string", branch.GetProperty("type").GetString());
        Assert.Contains("Historical", branch.GetProperty("description").GetString());
        Assert.Contains("[ReturnId,PassageId,start,length,quote]", branch.GetProperty("description").GetString());
        Assert.Contains("UTF-16", branch.GetProperty("description").GetString());
    }

    /// <summary>Checks the native descriptor's necessary byte ceiling without claiming end-to-end turn fit.</summary>
    [Fact]
    public void Historical_origin_contract_native_descriptor_meets_necessary_fifth_return_fence()
    {
        var options = CustomOpenAIClient.StrictJsonSchemaOptions(TimelineFactGuidedReviewContract.NativeSchema, "timeline_fact_guided_review");
        var descriptor = CustomOpenAIClient.GetStrictJsonSchemaSetting(options)!.WireFormat;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(descriptor).Length;
        Assert.True(bytes <= 4799, $"Native descriptor {bytes} bytes exceeds necessary fifth-return ceiling 4799; final six-turn fit needs functional proof.");
    }

    /// <summary>Exercises an opaque historical passage identity that is neither a GUID nor a field path.</summary>
    private const string HistoricalPassage = "opaque:not-a-guid/ 🚀\r\n";

    /// <summary>Builds the historical wire tuple with the exact literal and its UTF-16 span.</summary>
    private static JsonArray HistoricalTuple(string passage = HistoricalPassage) => new(Owner.ToString(), passage, 7, Literal.Length, Literal);

    /// <summary>Inserts duplicate historical origins around an original origin in both origin containers.</summary>
    private static JsonNode HistoricalWire(string passage = HistoricalPassage)
    {
        var root = JsonNode.Parse(Wire())!;
        var origin = JsonValue.Create(HistoricalTuple(passage).ToJsonString());
        foreach (var path in new[] { "additions.1.origins", "invalidationAssessments.0.targetOrigins" })
        {
            var origins = At(root, path).AsArray();
            origins.Clear();
            origins.Add(origin.DeepClone());
            origins.Add(JsonSerializer.SerializeToNode(Origin("Original"), TimelineFactGuidedReviewContract.Json));
            origins.Add(origin.DeepClone());
        }
        return root;
    }

    /// <summary>Checks exact serialized round-trip, including duplicate origin order and opaque identities.</summary>
    [Theory]
    [InlineData(HistoricalPassage)]
    [InlineData("Answer/Title/Content-are-opaque-not-field-assertions")]
    public void Historical_origin_contract_preserves_original_literals_root_ids_order_and_duplicates(string passage)
    {
        var wire = HistoricalWire(passage).ToJsonString();
        var parsed = TimelineFactGuidedReviewContract.Parse(wire);
        Assert.Equal(wire, JsonSerializer.Serialize(parsed, TimelineFactGuidedReviewContract.Json));
        foreach (var origins in new[] { parsed.Additions[1].Origins, parsed.InvalidationAssessments[0].TargetOrigins })
        {
            Assert.Equal(new[] { "Historical", "Original", "Historical" }, origins.Select(x => x.Namespace));
            Assert.Equal(origins[0], origins[2]);
            Assert.Null(origins[0].Source);
            Assert.Null(origins[0].Guided);
            Assert.Equal(new TimelineFactGuidedWireHistoricalSource(Owner, passage), origins[0].HistoricalSource);
            Assert.Equal(Literal, origins[0].Quote);
            Assert.Equal(Literal.Length, origins[0].Length);
            Assert.Equal(7, origins[0].Start);
            foreach (var options in new JsonSerializerOptions?[] { null, new(JsonSerializerDefaults.Web), TimelineFactGuidedReviewContract.Json })
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(origins[0], options);
                Assert.Equal(origins[0], JsonSerializer.Deserialize<TimelineFactGuidedWireOrigin>(bytes, options));
                using var source = JsonDocument.Parse(bytes);
                Assert.Equal(JsonValueKind.String, source.RootElement.ValueKind);
                using var tuple = JsonDocument.Parse(source.RootElement.GetString()!);
                Assert.Equal(5, tuple.RootElement.GetArrayLength());
                Assert.Equal(Owner, tuple.RootElement[0].GetGuid());
                Assert.Equal(passage, tuple.RootElement[1].GetString());
            }
        }
    }

    /// <summary>Checks that historical origins extend the closed contract with only the supported alternative.</summary>
    [Fact]
    public void Historical_origin_contract_schema_appends_only_the_closed_supported_historical_branch()
    {
        var properties = TimelineFactGuidedReviewContract.Schema.GetProperty("properties");
        foreach (var pair in new[] { ("additions", "origins"), ("invalidationAssessments", "targetOrigins") })
        {
            var branches = properties.GetProperty(pair.Item1).GetProperty("items").GetProperty("properties")
                .GetProperty(pair.Item2).GetProperty("items").GetProperty("anyOf");
            Assert.Equal(3, branches.GetArrayLength());
            AssertStrict(branches);
            Assert.All(new[] { branches[0], branches[1] }, branch => Assert.Equal(6, branch.GetProperty("properties").EnumerateObject().Count()));
            var origin = branches[2];
            Assert.Equal("string", origin.GetProperty("type").GetString());
            Assert.Contains("Historical", origin.GetProperty("description").GetString());
            Assert.Contains("[ReturnId,PassageId,start,length,quote]", origin.GetProperty("description").GetString());
            Assert.Contains("UTF-16", origin.GetProperty("description").GetString());
        }
    }

    /// <summary>Enumerates historical origin shape mutations for both wire containers.</summary>
    public static IEnumerable<object[]> HistoricalShapeCases()
    {
        foreach (var path in new[] { "additions.1.origins.0", "invalidationAssessments.0.targetOrigins.0" })
        {
            foreach (var mutation in new[] { "wrapper", "missing", "duplicate", "case" })
                yield return [path, "historicalSource", mutation];
            foreach (var extra in new[] { "unexpected", "namespace", "source", "guided", "start", "length", "quote",
                "candidateId", "factId", "reviewId", "RawId", "field", "answerReference" })
                yield return [path, extra, "extra"];
        }
    }

    /// <summary>Rejects missing, extra, duplicate, and differently cased historical shape fields.</summary>
    [Theory]
    [MemberData(nameof(HistoricalShapeCases))]
    public void Historical_origin_contract_rejects_every_missing_extra_duplicate_and_case_changed_property(
        string path, string property, string mutation)
    {
        var root = HistoricalWire();
        var parent = At(root, path[..path.LastIndexOf('.')]);
        var obj = new JsonObject { ["historicalSource"] = At(root, path).DeepClone() };
        parent[0] = obj;
        var value = obj[property]?.DeepClone();
        if (mutation == "missing") obj.Remove(property);
        if (mutation == "extra") obj[property] = "not-authority";
        if (mutation == "case")
        {
            obj.Remove(property);
            obj[char.ToUpperInvariant(property[0]) + property[1..]] = value;
        }
        var originWire = obj.ToJsonString();
        if (mutation == "duplicate")
            originWire = originWire.Insert(1, JsonSerializer.Serialize(property) + ":" + (value?.ToJsonString() ?? "null") + ",");
        var wire = root.ToJsonString().Replace(obj.ToJsonString(), originWire, StringComparison.Ordinal);
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Parse(wire));
        foreach (var options in new JsonSerializerOptions?[] { null, new(JsonSerializerDefaults.Web), TimelineFactGuidedReviewContract.Json })
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TimelineFactGuidedWireOrigin>(originWire, options));
    }

    /// <summary>Enumerates invalid historical identity, discriminator, and span values.</summary>
    public static IEnumerable<object[]> HistoricalValueCases() =>
        from path in new[] { "additions.1.origins.0", "invalidationAssessments.0.targetOrigins.0" }
        from mutation in new[] { "outer-null", "outer-array", "outer-object", "outer-number", "outer-boolean", "empty",
            "root-null", "root-object", "root-string", "root-number", "root-boolean", "trailing", "comment", "comma", "depth",
            "arity-zero", "arity-four", "arity-six", "id-null", "id-number", "id-object", "id-array", "id-empty", "id-format", "id-n-format",
            "passage-blank", "passage-null", "passage-number", "passage-array", "passage-object", "passage-surrogate",
            "negative-start", "start-over-bound", "fractional-start", "exponent-start", "string-start", "null-start", "object-start", "boolean-start",
            "zero-length", "negative-length", "length-over-bound", "fractional-length", "string-length", "null-length", "array-length", "boolean-length",
            "wrong-length", "span-overflow", "quote-blank", "quote-null", "quote-number", "quote-object", "quote-array", "quote-boolean",
            "unpaired-high", "unpaired-low", "reversed-surrogates", "missing-low", "trailing-high" }
        select new object[] { path, mutation };

    /// <summary>Rejects invalid identities and spans, including invalid UTF-16 and arithmetic overflow.</summary>
    [Theory]
    [MemberData(nameof(HistoricalValueCases))]
    public void Historical_origin_contract_rejects_invalid_discriminators_identity_fields_ranges_and_utf16(string path, string mutation)
    {
        var root = HistoricalWire();
        var parent = At(root, path[..path.LastIndexOf('.')]);
        var tuple = HistoricalTuple();
        string? encoded = null;
        JsonNode? outer = null;
        var changeOuter = true;
        switch (mutation)
        {
            case "outer-null": break;
            case "outer-array": outer = tuple; break;
            case "outer-object": outer = new JsonObject { ["returnId"] = Owner.ToString() }; break;
            case "outer-number": outer = JsonValue.Create(7); break;
            case "outer-boolean": outer = JsonValue.Create(true); break;
            default: changeOuter = false; break;
        }
        switch (mutation)
        {
            case "empty": encoded = ""; break;
            case "root-null": encoded = "null"; break;
            case "root-object": encoded = "{}"; break;
            case "root-string": encoded = "\"[]\""; break;
            case "root-number": encoded = "7"; break;
            case "root-boolean": encoded = "false"; break;
            case "trailing": encoded = tuple.ToJsonString() + " []"; break;
            case "comment": encoded = "/*comment*/" + tuple.ToJsonString(); break;
            case "comma": encoded = tuple.ToJsonString()[..^1] + ",]"; break;
            case "depth": encoded = "[[[[[[[[[[[[[[[[[[[]]]]]]]]]]]]]]]]]]]"; break;
            case "arity-zero": tuple.Clear(); break;
            case "arity-four": tuple.RemoveAt(4); break;
            case "arity-six": tuple.Add("extra"); break;
            case "id-null": tuple[0] = null; break;
            case "id-number": tuple[0] = 7; break;
            case "id-object": tuple[0] = new JsonObject { ["value"] = Owner.ToString() }; break;
            case "id-array": tuple[0] = new JsonArray(Owner.ToString()); break;
            case "id-empty": tuple[0] = Guid.Empty.ToString(); break;
            case "id-format": tuple[0] = "not-a-uuid"; break;
            case "id-n-format": tuple[0] = Owner.ToString("N"); break;
            case "passage-blank": tuple[1] = " \r\n"; break;
            case "passage-null": tuple[1] = null; break;
            case "passage-number": tuple[1] = 1; break;
            case "passage-array": tuple[1] = new JsonArray("opaque"); break;
            case "passage-object": tuple[1] = new JsonObject { ["value"] = "opaque" }; break;
            case "negative-start": tuple[2] = -1; break;
            case "start-over-bound": tuple[2] = (long)int.MaxValue + 1; break;
            case "fractional-start": tuple[2] = 0.5; break;
            case "exponent-start": tuple[2] = JsonNode.Parse("1e0"); break;
            case "string-start": tuple[2] = "7"; break;
            case "null-start": tuple[2] = null; break;
            case "object-start": tuple[2] = new JsonObject(); break;
            case "boolean-start": tuple[2] = true; break;
            case "zero-length": tuple[3] = 0; break;
            case "negative-length": tuple[3] = -1; break;
            case "length-over-bound": tuple[3] = (long)int.MaxValue + 1; break;
            case "fractional-length": tuple[3] = 1.5; break;
            case "string-length": tuple[3] = "3"; break;
            case "null-length": tuple[3] = null; break;
            case "array-length": tuple[3] = new JsonArray(3); break;
            case "boolean-length": tuple[3] = false; break;
            case "wrong-length": tuple[3] = Literal.Length - 1; break;
            case "span-overflow": tuple[2] = int.MaxValue; break;
            case "quote-blank": tuple[4] = " "; tuple[3] = 1; break;
            case "quote-null": tuple[4] = null; break;
            case "quote-number": tuple[4] = 7; break;
            case "quote-object": tuple[4] = new JsonObject(); break;
            case "quote-array": tuple[4] = new JsonArray(); break;
            case "quote-boolean": tuple[4] = false; break;
        }
        if (mutation.Contains("surrogate", StringComparison.Ordinal) || mutation is "unpaired-high" or "unpaired-low" or "missing-low" or "trailing-high")
        {
            tuple[mutation == "passage-surrogate" ? 1 : 4] = "HISTORICAL_SURROGATE";
            var escape = mutation switch
            {
                "unpaired-low" => "\\uDC00", "reversed-surrogates" => "\\uDC00\\uD800",
                "missing-low" => "\\uD800x", "trailing-high" => "x\\uD800", _ => "\\uD800"
            };
            encoded = tuple.ToJsonString().Replace("\"HISTORICAL_SURROGATE\"", "\"" + escape + "\"", StringComparison.Ordinal);
        }
        parent[0] = changeOuter ? outer : JsonValue.Create(encoded ?? tuple.ToJsonString());
        var wire = root.ToJsonString();
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Parse(wire));
        foreach (var options in new JsonSerializerOptions?[] { null, new(JsonSerializerDefaults.Web), TimelineFactGuidedReviewContract.Json })
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TimelineFactGuidedWireOrigin>(parent[0]?.ToJsonString() ?? "null", options));
    }

    /// <summary>Preserves the old origin representation and rejects extra properties even when their value is null.</summary>
    [Theory]
    [InlineData("Current")]
    [InlineData("Original")]
    [InlineData("Imported")]
    [InlineData("GUIDED")]
    public void Historical_origin_contract_preserves_old_origin_bytes_but_rejects_even_null_extra_property(string ns)
    {
        var origin = Origin(ns) with { HistoricalSource = null };
        var oldShape = new { origin.Namespace, origin.Source, origin.Guided, origin.Start, origin.Length, origin.Quote };
        foreach (var options in new JsonSerializerOptions?[] { null, new(JsonSerializerDefaults.Web), TimelineFactGuidedReviewContract.Json })
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(origin, options);
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(oldShape, options), bytes);
            Assert.Equal(origin, JsonSerializer.Deserialize<TimelineFactGuidedWireOrigin>(bytes, options));
        }
        var (oldNamespace, oldSource, oldGuided, oldStart, oldLength, oldQuote) = origin;
        Assert.Equal((origin.Namespace, origin.Source, origin.Guided, origin.Start, origin.Length, origin.Quote),
            (oldNamespace, oldSource, oldGuided, oldStart, oldLength, oldQuote));
        foreach (var path in new[] { "additions.1.origins.0", "invalidationAssessments.0.targetOrigins.0" })
        {
            var root = JsonNode.Parse(Wire())!;
            var parent = At(root, path[..path.LastIndexOf('.')]);
            parent[0] = JsonSerializer.SerializeToNode(origin, TimelineFactGuidedReviewContract.Json);
            Assert.NotNull(TimelineFactGuidedReviewContract.Parse(root.ToJsonString()));
            parent[0]!["historicalSource"] = null;
            Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Parse(root.ToJsonString()));
        }
    }

    /// <summary>Checks the whole-wire UTF-8 cap without inventing a separate per-string cap.</summary>
    [Fact]
    public void Historical_origin_contract_keeps_whole_utf8_byte_limit_without_new_individual_string_limits()
    {
        var root = HistoricalWire();
        var tuple = HistoricalTuple(new string('x', 8192));
        At(root, "additions.1.origins")[0] = tuple.ToJsonString();
        var wire = root.ToJsonString();
        wire += new string(' ', 512 * 1024 - Encoding.UTF8.GetByteCount(wire));
        Assert.Equal(512 * 1024, Encoding.UTF8.GetByteCount(wire));
        Assert.NotNull(TimelineFactGuidedReviewContract.Parse(wire));
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Parse(wire + " "));
    }

    /// <summary>Exercises historical origin parsing and rejection through the real adapter with scripted HTTP.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Historical_origin_contract_native_fake_http_boundary_parses_codec_and_rejects_malformed(bool malformed)
    {
        var root = HistoricalWire();
        if (malformed) At(root, "invalidationAssessments.0.targetOrigins")[0] = "[null]";
        var wire = root.ToJsonString();
        using var provider = new Provider(wire);
        if (malformed) await Assert.ThrowsAsync<TimelineFactConflictException>(() => RunNative(provider));
        else Assert.Equal(wire, JsonSerializer.Serialize(await RunNative(provider), TimelineFactGuidedReviewContract.Json));
        Assert.Equal(1, provider.Calls); // Local fake HTTP only, no real provider.
    }

    /// <summary>Checks escaped inner JSON, exact decoded literals, and the inclusive checked span boundary.</summary>
    [Fact]
    public void Historical_origin_contract_accepts_escaped_inner_json_exact_literals_and_checked_upper_span_boundary()
    {
        var root = HistoricalWire();
        const string encoded = " [ \"44444444-4444-4444-4444-444444444444\", \"\\u006fpaque/\\uD83D\\uDE80\", 2147483644, 3, \"a\\\"b\" ] ";
        foreach (var path in new[] { "additions.1.origins", "invalidationAssessments.0.targetOrigins" })
            At(root, path)[0] = encoded;
        var wire = root.ToJsonString();
        var parsed = TimelineFactGuidedReviewContract.Parse(wire);
        Assert.Equal(wire, root.ToJsonString()); // Decoding does not rewrite the raw candidate JSON.
        foreach (var origin in new[] { parsed.Additions[1].Origins[0], parsed.InvalidationAssessments[0].TargetOrigins[0] })
        {
            Assert.Equal("opaque/🚀", origin.HistoricalSource!.PassageId);
            Assert.Equal("a\"b", origin.Quote);
            Assert.Equal(int.MaxValue - 3, origin.Start);
            Assert.Equal(3, origin.Length);
        }
    }

    /// <summary>Enforces inner tuple byte and depth bounds independently of caller JSON options.</summary>
    [Fact]
    public void Historical_origin_contract_bounds_inner_bytes_and_depth_even_with_default_serializer_options()
    {
        var tuple = HistoricalTuple().ToJsonString();
        var atLimit = tuple + new string(' ', 512 * 1024 - Encoding.UTF8.GetByteCount(tuple));
        foreach (var options in new JsonSerializerOptions?[] { null, new(JsonSerializerDefaults.Web), TimelineFactGuidedReviewContract.Json })
        {
            string Wrap(string inner) => JsonSerializer.Serialize(inner);
            Assert.NotNull(JsonSerializer.Deserialize<TimelineFactGuidedWireOrigin>(Wrap(atLimit), options));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TimelineFactGuidedWireOrigin>(Wrap(atLimit + " "), options));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TimelineFactGuidedWireOrigin>(Wrap("[[[[]]]]"), options));
        }
    }

    /// <summary>Rejects an out-of-range cause structurally rather than exposing a result.</summary>
    [Fact]
    public void Out_of_range_cause_is_not_an_unadmitted_structural_result()
    {
        var node = JsonNode.Parse(Wire())!;
        node["invalidations"]![0]!["invalidatingAdditionIndex"] = 2;
        node["invalidationAssessments"]![0]!["invalidatingAdditionIndex"] = 2;
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Parse(node.ToJsonString()));
    }

    /// <summary>Checks exact literals, order, multiplicity, typed namespaces, and cause mapping on parse.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parsing_preserves_literals_order_multiplicity_namespaces_and_exact_causes(bool virtualTarget)
    {
        var parsed = TimelineFactGuidedReviewContract.Parse(Wire(virtualTarget));
        Assert.Equal(Wire(virtualTarget), JsonSerializer.Serialize(parsed, TimelineFactGuidedReviewContract.Json));
        Assert.Equal(1, Assert.Single(parsed.Invalidations).InvalidatingAdditionIndex);
        Assert.Equal(1, Assert.Single(parsed.InvalidationAssessments).InvalidatingAdditionIndex);
        Assert.Equal(Literal, parsed.Additions[1].Text);
        Assert.Equal(Literal, parsed.Additions[1].SourceQuote);
        Assert.Equal(new[] { "Current", "Original", "Imported", "GUIDED", "Imported" }, parsed.Additions[1].Origins.Select(x => x.Namespace));
        Assert.Equal(parsed.Additions[1].Origins[2], parsed.Additions[1].Origins[4]);
        Assert.Equal(Candidate, parsed.Additions[1].Origins[3].Guided!.Candidate);
        Assert.Equal(7, parsed.Additions[1].Origins[3].Start);
        Assert.Equal(Literal.Length, parsed.Additions[1].Origins[3].Length);
        Assert.Equal(Target(virtualTarget), parsed.Invalidations[0].Target);
    }

    /// <summary>Checks that both origin containers inline the same source and guided branch shapes.</summary>
    [Fact]
    public void Canonical_origin_union_inlines_one_shared_source_branch_and_one_guided_branch_in_both_containers()
    {
        var properties = TimelineFactGuidedReviewContract.Schema.GetProperty("properties");
        var additions = properties.GetProperty("additions").GetProperty("items").GetProperty("properties").GetProperty("origins");
        var assessments = properties.GetProperty("invalidationAssessments").GetProperty("items").GetProperty("properties").GetProperty("targetOrigins");
        Assert.True(JsonElement.DeepEquals(additions, assessments));
        foreach (var container in new[] { additions, assessments })
        {
            AssertStrict(container);
            var branches = container.GetProperty("items").GetProperty("anyOf").EnumerateArray().ToArray();
            Assert.Equal(3, branches.Length);
            var source = branches[0].GetProperty("properties");
            Assert.Equal(new[] { "Current", "Original", "Imported" },
                source.GetProperty("namespace").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal(2, source.GetProperty("source").GetProperty("anyOf").GetArrayLength());
            Assert.Equal("null", source.GetProperty("guided").GetProperty("type").GetString());
            var guided = branches[1].GetProperty("properties");
            Assert.Equal("GUIDED", Assert.Single(guided.GetProperty("namespace").GetProperty("enum").EnumerateArray()).GetString());
            Assert.Equal("null", guided.GetProperty("source").GetProperty("type").GetString());
            Assert.Equal("GUIDED", Assert.Single(guided.GetProperty("guided").GetProperty("properties")
                .GetProperty("namespace").GetProperty("enum").EnumerateArray()).GetString());
            Assert.Equal("string", branches[2].GetProperty("type").GetString());
            Assert.Contains("Historical", branches[2].GetProperty("description").GetString());
            Assert.Contains("[ReturnId,PassageId,start,length,quote]", branches[2].GetProperty("description").GetString());
            Assert.Contains("UTF-16", branches[2].GetProperty("description").GetString());
        }
    }

    /// <summary>Expands native local references and compares the resulting schema to the complete canonical contract.</summary>
    [Fact]
    public void Native_local_definitions_expand_to_the_entire_unchanged_closed_canonical_schema()
    {
        var native = TimelineFactGuidedReviewContract.NativeSchema;
        Assert.Equal("object", native.GetProperty("type").GetString());
        Assert.False(native.GetProperty("additionalProperties").GetBoolean());
        Assert.True(native.TryGetProperty("$defs", out var definitions), "Native projection must factor repeated identical subtrees.");
        var names = definitions.EnumerateObject().Select(x => x.Name).ToArray();
        Assert.Equal(new[] { "c", "o", "t", "s", "u", "i", "l" }, names); // Candidate/origins array/target/text/UUID/index/length.
        var used = new HashSet<string>(StringComparer.Ordinal);
        JsonNode? Expand(JsonElement node, HashSet<string> ancestors, bool root = false)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                if (node.TryGetProperty("$ref", out var reference))
                {
                    Assert.Single(node.EnumerateObject()); // No siblings or hidden relaxed constraints.
                    var path = reference.GetString()!;
                    Assert.StartsWith("#/$defs/", path, StringComparison.Ordinal);
                    var name = path[8..];
                    Assert.Contains(name, names);
                    Assert.DoesNotContain(name, ancestors); // All references resolve locally without cycles.
                    used.Add(name);
                    return Expand(definitions.GetProperty(name), new(ancestors, StringComparer.Ordinal) { name });
                }
                var result = new JsonObject();
                foreach (var property in node.EnumerateObject())
                    if (!root || property.Name != "$defs") result.Add(property.Name, Expand(property.Value, ancestors));
                return result;
            }
            if (node.ValueKind == JsonValueKind.Array)
                return new JsonArray(node.EnumerateArray().Select(x => Expand(x, ancestors)).ToArray());
            return JsonNode.Parse(node.GetRawText());
        }
        var expanded = Expand(native, new(StringComparer.Ordinal), root: true)!;
        Assert.Equal(names.Order(), used.Order()); // No unused definitions/extras.
        Assert.Equal(TimelineFactGuidedReviewContract.Schema.GetRawText(), expanded.ToJsonString());
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(native).Length < JsonSerializer.SerializeToUtf8Bytes(TimelineFactGuidedReviewContract.Schema).Length);
        var options = CustomOpenAIClient.StrictJsonSchemaOptions(native, "timeline_fact_guided_review");
        var descriptor = CustomOpenAIClient.GetStrictJsonSchemaSetting(options)!.WireFormat;
        Assert.True(descriptor.GetProperty("json_schema").GetProperty("strict").GetBoolean());
        Assert.Equal(native.GetRawText(), descriptor.GetProperty("json_schema").GetProperty("schema").GetRawText());
    }

    /// <summary>Checks that primitive references share only exact, byte-saving text, UUID, and index declarations.</summary>
    [Fact]
    public void Native_primitives_share_only_exact_byte_saving_text_uuid_and_nonnegative_index_nodes()
    {
        var native = TimelineFactGuidedReviewContract.NativeSchema;
        var definitions = native.GetProperty("$defs");
        var properties = TimelineFactGuidedReviewContract.Schema.GetProperty("properties");
        var addition = properties.GetProperty("additions").GetProperty("items").GetProperty("properties");
        var intent = properties.GetProperty("invalidations").GetProperty("items").GetProperty("properties");
        var known = new Dictionary<string, JsonElement>
        {
            ["s"] = addition.GetProperty("text"),
            ["u"] = intent.GetProperty("target").GetProperty("anyOf")[0].GetProperty("properties").GetProperty("factId"),
            ["i"] = intent.GetProperty("invalidatingAdditionIndex"),
            ["l"] = addition.GetProperty("origins").GetProperty("items").GetProperty("anyOf")[0].GetProperty("properties").GetProperty("length")
        };
        static int CountReference(JsonElement node, string reference) => node.ValueKind switch
        {
            JsonValueKind.Object => node.TryGetProperty("$ref", out var value) && value.GetString() == reference ? 1
                : node.EnumerateObject().Sum(x => CountReference(x.Value, reference)),
            JsonValueKind.Array => node.EnumerateArray().Sum(x => CountReference(x, reference)),
            _ => 0
        };
        foreach (var (name, original) in known)
        {
            Assert.True(definitions.TryGetProperty(name, out var definition), $"Missing exact shared primitive: {name}");
            Assert.Equal(original.GetRawText(), definition.GetRawText());
            Assert.False(definition.TryGetProperty("$ref", out _)); // Never reference its own body.
            var reference = "#/$defs/" + name;
            var count = CountReference(native, reference);
            Assert.True(count > 1);
            var referenceBytes = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["$ref"] = reference }).Length;
            var definitionBytes = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, JsonElement> { [name] = definition }).Length;
            Assert.True(count * (Encoding.UTF8.GetByteCount(original.GetRawText()) - referenceBytes) > definitionBytes);
        }
        Native_local_definitions_expand_to_the_entire_unchanged_closed_canonical_schema();
    }

    /// <summary>Enumerates source and guided origin cases for both wire containers.</summary>
    public static IEnumerable<object[]> OriginParityCases()
    {
        foreach (var path in new[] { "additions.1.origins.0", "invalidationAssessments.0.targetOrigins.0" })
            foreach (var ns in new[] { "Current", "Original", "Imported", "GUIDED" })
                foreach (var field in ns == "GUIDED" ? new[] { "" } : new[] { "Title", "Content", "Answer" })
                    yield return [path, ns, field];
    }

    /// <summary>Checks origin validation parity between addition and target evidence.</summary>
    [Theory]
    [MemberData(nameof(OriginParityCases))]
    public void Origin_union_preserves_source_answer_and_guided_acceptance_and_rejection_in_both_containers(
        string path, string ns, string field)
    {
        var root = JsonNode.Parse(Wire())!;
        var origin = JsonSerializer.SerializeToNode(Origin(ns), TimelineFactGuidedReviewContract.Json)!;
        if (ns != "GUIDED")
        {
            origin["source"]!["field"] = field;
            origin["source"]!["answerReference"] = field == "Answer" ? "original-answer-reference" : null;
        }
        var parent = At(root, path[..path.LastIndexOf('.')]);
        parent[0] = origin;
        var wire = root.ToJsonString();
        var parsed = TimelineFactGuidedReviewContract.Parse(wire);
        Assert.True(JsonElement.DeepEquals(OwnedJson(wire), JsonSerializer.SerializeToElement(parsed, TimelineFactGuidedReviewContract.Json)));
        var retained = path.StartsWith("additions", StringComparison.Ordinal)
            ? parsed.Additions[1].Origins[0] : parsed.InvalidationAssessments[0].TargetOrigins[0];
        Assert.Equal(ns, retained.Namespace);
        // Source candidate is the carrying candidate, not the Historical target or an output ID.
        if (ns != "GUIDED") Assert.Equal(Candidate, retained.Source!.CandidateId);
        else Assert.Equal(Candidate, retained.Guided!.Candidate);

        foreach (var mutation in new[] { "unknown", "case", "null", "mixed", "neither", "wrong-branch", "extra", "missing", "answer-branch", "inner-branch" })
        {
            var bad = root.DeepClone();
            var changed = At(bad, path);
            switch (mutation)
            {
                case "unknown": changed["namespace"] = "Unknown"; break;
                case "case": changed["namespace"] = ns.ToLowerInvariant(); break;
                case "null": changed["namespace"] = null; break;
                case "mixed": changed[ns == "GUIDED" ? "source" : "guided"] = JsonSerializer.SerializeToNode(
                    ns == "GUIDED" ? (object)Origin("Current").Source! : Origin("GUIDED").Guided!, TimelineFactGuidedReviewContract.Json); break;
                case "neither": changed["source"] = null; changed["guided"] = null; break;
                case "wrong-branch": changed["namespace"] = ns == "GUIDED" ? "Imported" : "GUIDED"; break;
                case "extra": changed["unexpected"] = "not-authority"; break;
                case "missing": changed.AsObject().Remove("quote"); break;
                case "answer-branch":
                    if (ns == "GUIDED") changed["guided"]!["questionId"] = null;
                    else changed["source"]!["answerReference"] = field == "Answer" ? null : "not-null";
                    break;
                case "inner-branch": changed[ns == "GUIDED" ? "guided" : "source"]![ns == "GUIDED" ? "namespace" : "field"] = "Unknown"; break;
            }
            Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Parse(bad.ToJsonString()));
        }
    }

    /// <summary>Clones the parsed root so test data survives document disposal.</summary>
    private static JsonElement OwnedJson(string wire)
    {
        using var document = JsonDocument.Parse(wire);
        return document.RootElement.Clone();
    }

    private static readonly string[] ObjectPaths =
    [
        "", "additions.1", "additions.1.origins.0", "additions.1.origins.0.source",
        "additions.1.origins.0.source.candidateId", "additions.1.origins.2.source",
        "additions.1.origins.3.guided", "additions.1.origins.3.guided.candidate",
        "invalidations.0", "invalidations.0.target", "questions.0", "invalidationAssessments.0",
        "invalidationAssessments.0.target", "invalidationAssessments.0.targetOrigins.0",
        "invalidationAssessments.0.targetOrigins.0.source"
    ];

    /// <summary>Enumerates invalid property shapes for relevant wire objects.</summary>
    public static IEnumerable<object[]> ShapeCases() => ObjectPaths.SelectMany(path =>
        new[] { "missing", "unknown", "duplicate", "case" }.Select(mutation => new object[] { path, mutation }));

    /// <summary>Traverses the fixture's dotted paths through JSON objects and arrays.</summary>
    private static JsonNode At(JsonNode root, string path)
    {
        var node = root;
        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
            node = int.TryParse(part, out var index) ? node[index]! : node[part]!;
        return node;
    }

    /// <summary>Mutates one object's property shape without changing the surrounding wire.</summary>
    private static string BreakShape(string path, string mutation)
    {
        var root = JsonNode.Parse(Wire())!;
        var obj = At(root, path).AsObject();
        var first = obj.First();
        if (mutation == "missing") obj.Remove(first.Key);
        if (mutation == "unknown") obj["unexpected"] = "untrusted";
        if (mutation == "case")
        {
            obj.Remove(first.Key);
            obj[char.ToUpperInvariant(first.Key[0]) + first.Key[1..]] = first.Value;
        }
        if (mutation != "duplicate") return root.ToJsonString();
        // JsonNode cannot hold duplicate properties. Insert into the exact serialized object,
        // leaving the rest of the wire valid so this exercises pre-deserialization rejection.
        var original = obj.ToJsonString();
        var duplicate = original.Insert(1, JsonSerializer.Serialize(first.Key) + ":" + first.Value!.ToJsonString() + ",");
        return root.ToJsonString().Replace(original, duplicate, StringComparison.Ordinal);
    }

    /// <summary>Checks that each relevant wire object rejects missing, unknown, duplicate, and wrong-case properties.</summary>
    [Theory]
    [MemberData(nameof(ShapeCases))]
    public void Every_relevant_object_rejects_missing_unknown_duplicate_and_wrong_case_fields(string path, string mutation)
        => Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Parse(BreakShape(path, mutation)));

    private static readonly string[] BadValues =
    [
        "null-additions", "null-invalidations", "null-questions", "null-invalidationAssessments", "null-origins", "null-targetOrigins",
        "historical-empty-id", "historical-bad-id", "historical-empty-fingerprint", "historical-with-session",
        "virtual-with-history", "virtual-with-fingerprint", "virtual-without-session", "virtual-empty-output",
        "target-case", "target-null", "negative-cause", "fractional-cause", "string-cause", "assessment-cause",
        "assessment-target", "assessment-fingerprint", "orphan", "missing-assessment", "duplicate-assessment", "duplicate-invalidation",
        "replacement-claim", "replacement-quote", "empty-text", "null-reason", "wrong-scope-type",
        "origin-case", "origin-both-branches", "origin-neither-branch", "guided-as-imported", "guided-inner-namespace",
        "guided-empty-owner", "guided-empty-candidate", "guided-zero-round", "guided-empty-question", "guided-empty-answer",
        "source-empty-candidate", "source-empty-passage", "source-empty-fingerprint", "source-answer-without-reference",
        "source-content-with-answer-reference", "source-field-case", "negative-start", "zero-length", "wrong-length", "span-overflow",
        "unpaired-high-surrogate", "unpaired-low-surrogate", "assessment-span"
    ];
    /// <summary>Enumerates invalid discriminator, span, and causal-value combinations.</summary>
    public static IEnumerable<object[]> ValueCases() => BadValues.Select(x => new object[] { x });

    /// <summary>Builds the wire payload containing the selected invalid value.</summary>
    private static string BadWire(string mutation)
    {
        var root = JsonNode.Parse(Wire())!;
        var intent = root["invalidations"]![0]!;
        var assessment = root["invalidationAssessments"]![0]!;
        var target = intent["target"]!;
        var addition = root["additions"]![1]!;
        var origin = addition["origins"]![0]!;
        var source = origin["source"]!;
        var guidedOrigin = addition["origins"]![3]!;
        var guided = guidedOrigin["guided"]!;
        if (mutation.StartsWith("null-", StringComparison.Ordinal))
        {
            var name = mutation[5..];
            if (name == "origins") addition[name] = null;
            else if (name == "targetOrigins") assessment[name] = null;
            else root[name] = null;
        }
        switch (mutation)
        {
            case "historical-empty-id": target["factId"] = Guid.Empty.ToString(); break;
            case "historical-bad-id": target["factId"] = "not-an-id"; break;
            case "historical-empty-fingerprint": target["sourceFingerprint"] = " "; break;
            case "historical-with-session": target["sessionId"] = Session.ToString(); break;
            case "virtual-with-history": target["namespace"] = "Virtual"; break;
            case "virtual-with-fingerprint":
            case "virtual-without-session":
            case "virtual-empty-output":
                intent["target"] = JsonSerializer.SerializeToNode(Target(true), TimelineFactGuidedReviewContract.Json);
                target = intent["target"]!;
                if (mutation == "virtual-with-fingerprint") target["sourceFingerprint"] = "fabricated";
                if (mutation == "virtual-without-session") target["sessionId"] = null;
                if (mutation == "virtual-empty-output") target["outputId"] = Guid.Empty.ToString();
                break;
            case "target-case": target["namespace"] = "historical"; break;
            case "target-null": intent["target"] = null; break;
            case "negative-cause": intent["invalidatingAdditionIndex"] = -1; break;
            case "fractional-cause": intent["invalidatingAdditionIndex"] = 1.5; break;
            case "string-cause": intent["invalidatingAdditionIndex"] = "1"; break;
            case "assessment-cause": assessment["invalidatingAdditionIndex"] = 0; break;
            case "assessment-target": assessment["target"]!["factId"] = Output.ToString(); break;
            case "assessment-fingerprint": assessment["target"]!["sourceFingerprint"] = "substitution"; break;
            case "orphan": root["invalidations"] = new JsonArray(); break;
            case "missing-assessment": root["invalidationAssessments"] = new JsonArray(); break;
            case "duplicate-assessment": root["invalidationAssessments"]!.AsArray().Add(assessment.DeepClone()); break;
            case "duplicate-invalidation": root["invalidations"]!.AsArray().Add(intent.DeepClone()); break;
            case "replacement-claim": assessment["replacementClaim"] = Literal.Normalize(); break;
            case "replacement-quote": assessment["replacementQuote"] = Literal.Trim(); break;
            case "empty-text": addition["text"] = ""; break;
            case "null-reason": intent["reason"] = null; break;
            case "wrong-scope-type": assessment["sameScope"] = "true"; break;
            case "origin-case": origin["namespace"] = "current"; break;
            case "origin-both-branches": origin["guided"] = guided.DeepClone(); break;
            case "origin-neither-branch": origin["source"] = null; break;
            case "guided-as-imported": guidedOrigin["namespace"] = "Imported"; break;
            case "guided-inner-namespace": guided["namespace"] = "IMPORTED"; break;
            case "guided-empty-owner": guided["ownerId"] = Guid.Empty.ToString(); break;
            case "guided-empty-candidate": guided["candidate"]!["additionId"] = Guid.Empty.ToString(); break;
            case "guided-zero-round": guided["round"] = 0; break;
            case "guided-empty-question": guided["questionId"] = Guid.Empty.ToString(); break;
            case "guided-empty-answer": guided["answerId"] = Guid.Empty.ToString(); break;
            case "source-empty-candidate": source["candidateId"]!["generationId"] = Guid.Empty.ToString(); break;
            case "source-empty-passage": source["passageId"] = ""; break;
            case "source-empty-fingerprint": source["sourceFingerprint"] = ""; break;
            case "source-answer-without-reference": source["field"] = "Answer"; break;
            case "source-content-with-answer-reference": source["answerReference"] = "invented"; break;
            case "source-field-case": source["field"] = "content"; break;
            case "negative-start": origin["start"] = -1; break;
            case "zero-length": origin["length"] = 0; break;
            case "wrong-length": origin["length"] = Literal.Length - 1; break;
            case "span-overflow": origin["start"] = int.MaxValue; break;
            case "unpaired-high-surrogate":
            case "unpaired-low-surrogate":
                origin["quote"] = "SURROGATE_SENTINEL";
                return root.ToJsonString().Replace("\"SURROGATE_SENTINEL\"",
                    mutation == "unpaired-high-surrogate" ? "\"\\uD800\"" : "\"\\uDC00\"", StringComparison.Ordinal);
            case "assessment-span": assessment["targetOrigins"]![0]!["length"] = 1; break;
        }
        // Keep the pair aligned for malformed targets: a mismatch must not accidentally be
        // the reason a broken namespace/nullability branch appears to fail closed.
        if (mutation.StartsWith("historical-", StringComparison.Ordinal) || mutation.StartsWith("virtual-", StringComparison.Ordinal)
            || mutation is "target-case" or "target-null") assessment["target"] = intent["target"]?.DeepClone();
        return root.ToJsonString();
    }

    /// <summary>Rejects malformed wire values without repairing branch, cause, or span information.</summary>
    [Theory]
    [MemberData(nameof(ValueCases))]
    public void Malformed_values_branches_causal_pairs_and_utf16_spans_fail_closed(string mutation)
        => Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Parse(BadWire(mutation)));

    /// <summary>Checks that structural parsing does not infer semantic source membership or a separate item cap.</summary>
    [Theory]
    [InlineData("additions")]
    [InlineData("origins")]
    [InlineData("pairs")]
    [InlineData("questions")]
    public void No_incidental_200_item_policy_or_semantic_source_membership_is_inferred(string collection)
    {
        var original = Result();
        var assessment = original.InvalidationAssessments[0] with
        {
            SameScope = false, Relationship = "Unverified model judgment",
            TargetOrigins = [Origin("Original", "Not proved to occur in any source")]
        };
        var result = original with { InvalidationAssessments = [assessment] };
        var targets = Enumerable.Range(0, 201).Select(i => new TimelineFactGuidedWireTarget("Virtual", null, null, Session,
            new Guid(i + 1, 0, 0, new byte[8]))).ToArray();
        if (collection == "additions") result = result with
        {
            Additions = Enumerable.Repeat(original.Additions[1] with { Origins = [Origin("GUIDED")] }, 201).ToArray(),
            Invalidations = [original.Invalidations[0] with { InvalidatingAdditionIndex = 200 }],
            InvalidationAssessments = [assessment with { InvalidatingAdditionIndex = 200 }]
        };
        if (collection == "origins") result = result with
        {
            Additions = [original.Additions[0], original.Additions[1] with { Origins = Enumerable.Repeat(Origin("GUIDED"), 201).ToArray() }]
        };
        if (collection == "pairs") result = result with
        {
            Invalidations = targets.Select(t => new TimelineFactGuidedWireInvalidation(t, "literal reason", 1)).ToArray(),
            InvalidationAssessments = targets.Select(t => assessment with { Target = t }).ToArray()
        };
        if (collection == "questions") result = result with { Questions = Enumerable.Repeat(original.Questions[0], 201).ToArray() };
        var wire = JsonSerializer.Serialize(result, TimelineFactGuidedReviewContract.Json);
        Assert.True(Encoding.UTF8.GetByteCount(wire) <= 512 * 1024); // Count policy is distinct from the unchanged byte cap.
        var parsed = TimelineFactGuidedReviewContract.Parse(wire);
        Assert.Equal(201, collection switch
        {
            "additions" => parsed.Additions.Count, "origins" => parsed.Additions[1].Origins.Count,
            "pairs" => parsed.Invalidations.Count, _ => parsed.Questions.Count
        });
        Assert.Equal(parsed.Invalidations.Count, parsed.InvalidationAssessments.Count);
        Assert.False(parsed.InvalidationAssessments[0].SameScope); // No semantic admission here.
        Assert.Equal("Not proved to occur in any source", parsed.InvalidationAssessments[0].TargetOrigins[0].Quote);
    }

    /// <summary>Recursively checks closed objects, required properties, and the absence of an inferred item cap.</summary>
    private static void AssertStrict(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            Assert.False(node.TryGetProperty("maxItems", out _));
            if (node.TryGetProperty("properties", out var properties))
            {
                Assert.False(node.GetProperty("additionalProperties").GetBoolean());
                Assert.Equal(properties.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal),
                    node.GetProperty("required").EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal));
            }
            foreach (var property in node.EnumerateObject()) AssertStrict(property.Value);
        }
        else if (node.ValueKind == JsonValueKind.Array)
            foreach (var item in node.EnumerateArray()) AssertStrict(item);
    }

    /// <summary>Supplies synthetic HTTP behind the real adapter and harness without opening a network socket.</summary>
    /// <param name="wire">Assistant content returned in the scripted completion.</param>
    /// <param name="finish">Native completion reason for the scripted choice.</param>
    /// <param name="refusal">Optional refusal metadata.</param>
    /// <param name="tool">Whether to inject an unsolicited tool call.</param>
    /// <param name="choices">Number of native choices in the envelope.</param>
    private sealed class Provider(string wire, string? finish = "stop", string? refusal = null, bool tool = false,
        int choices = 1) : HttpMessageHandler
    {
        /// <summary>Counts attempted native requests, including any unexpected second attempt.</summary>
        public int Calls { get; private set; }

        /// <summary>Holds the detached request body for later schema assertions.</summary>
        public JsonElement Request { get; private set; }

        /// <summary>Checks the strict outbound schema and returns the configured native response.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.Equal(1, Calls); // A rejected tool turn must not reach a second HTTP request.
            Assert.EndsWith("/chat/completions", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Request = body.RootElement.Clone();
            var format = Request.GetProperty("response_format");
            Assert.Equal("json_schema", format.GetProperty("type").GetString());
            var contract = format.GetProperty("json_schema");
            Assert.Equal("timeline_fact_guided_review", contract.GetProperty("name").GetString());
            Assert.True(contract.GetProperty("strict").GetBoolean());
            AssertStrict(contract.GetProperty("schema"));
            Assert.False(Request.TryGetProperty("tools", out var declarations) && declarations.GetArrayLength() != 0);
            var message = new JsonObject { ["role"] = "assistant", ["content"] = wire };
            if (refusal is not null) message["refusal"] = refusal;
            if (tool) message["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = "unsolicited", ["type"] = "function", ["function"] = new JsonObject
                { ["name"] = "fetch_fact_contexts", ["arguments"] = "{}" }
            });
            var response = new JsonObject
            {
                ["id"] = "offline-guided", ["model"] = "gpt-4o-mini", ["created"] = 0,
                ["choices"] = new JsonArray(Enumerable.Range(0, choices).Select(i => (JsonNode)new JsonObject
                    { ["index"] = i, ["finish_reason"] = finish, ["message"] = message.DeepClone() }).ToArray())
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(response.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Runs the prepared contract through the real native harness with scripted HTTP.</summary>
    private static async Task<TimelineFactGuidedReviewResult> RunNative(Provider provider,
        TimelineFactOptimizationAgent.PreparedRequest? request = null)
    {
        request ??= TimelineFactGuidedReviewContract.Prepare(new { original = Literal });
        using var http = new HttpClient(provider);
        var runner = new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http, new(false)));
        runner.Init("guided-wire-test", "gpt-4o-mini", request.Instructions, request.Tools);
        var response = await runner.RunAsync<TimelineFactGuidedReviewResult>(request.Payload, request.Options, default);
        return response.Result!;
    }

    /// <summary>Round-trips historical and virtual literals through the strict native schema.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_strict_nested_guided_schema_roundtrips_historical_and_virtual_literals(bool virtualTarget)
    {
        using var provider = new Provider(Wire(virtualTarget));
        var result = await RunNative(provider);
        Assert.Equal(1, provider.Calls);
        Assert.Equal(Wire(virtualTarget), JsonSerializer.Serialize(result, TimelineFactGuidedReviewContract.Json));
        var schema = provider.Request.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema");
        var targets = schema.GetProperty("properties").GetProperty("invalidations").GetProperty("items")
            .GetProperty("properties").GetProperty("target").GetProperty("anyOf");
        Assert.Equal("null", targets[0].GetProperty("properties").GetProperty("outputId").GetProperty("type").GetString());
        Assert.Equal("null", targets[1].GetProperty("properties").GetProperty("sourceFingerprint").GetProperty("type").GetString());
        var user = provider.Request.GetProperty("messages").EnumerateArray().Last(x => x.GetProperty("role").GetString() == "user");
        Assert.Equal(Literal, JsonNode.Parse(user.GetProperty("content").GetString()!)!["original"]!.GetValue<string>());
    }

    /// <summary>Rejects invalid native metadata and unsolicited tools without dispatching a follow-up.</summary>
    [Theory]
    [InlineData("length", null, false, 1)]
    [InlineData("content_filter", null, false, 1)]
    [InlineData("function_call", null, false, 1)]
    [InlineData("tool_calls", null, true, 1)]
    [InlineData("stop", null, true, 1)]
    [InlineData("stop", "refused", false, 1)]
    [InlineData("stop", "", false, 1)]
    [InlineData(null, null, false, 1)]
    [InlineData("unknown", null, false, 1)]
    [InlineData("stop", null, false, 0)]
    [InlineData("stop", null, false, 2)]
    public async Task Invalid_native_provider_metadata_and_unsolicited_tools_fail_before_any_second_request(
        string? finish, string? refusal, bool tool, int choices)
    {
        using var provider = new Provider(Wire(), finish, refusal, tool, choices);
        var error = await Record.ExceptionAsync(() => RunNative(provider));
        Assert.True(error is TimelineFactConflictException or TimelineFactProviderException, error?.ToString());
        Assert.Equal(1, provider.Calls);
    }

    /// <summary>Requires native execution to reject structurally invalid wire before exposing a typed result.</summary>
    [Theory]
    [InlineData("assessment-cause")]
    [InlineData("virtual-with-fingerprint")]
    [InlineData("guided-inner-namespace")]
    [InlineData("span-overflow")]
    public async Task Native_pipeline_rejects_structural_wire_without_exposing_a_typed_result(string mutation)
    {
        using var provider = new Provider(BadWire(mutation));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => RunNative(provider));
        Assert.Equal(1, provider.Calls);
    }

    /// <summary>Rejects malformed JSON and JSON roots that are not result objects.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    public void Malformed_json_and_nonobject_roots_are_not_results(string? wire)
        => Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Parse(wire!));

    /// <summary>Checks rejection for missing provider metadata, duplicate properties, and oversized responses.</summary>
    [Fact]
    public void Missing_native_metadata_duplicate_wire_and_response_byte_overflow_are_errors()
    {
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.ValidateResponse(
            new ChatResponse(new ChatMessage(ChatRole.Assistant, Wire()))));
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Parse(BreakShape("invalidations.0.target", "duplicate")));
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Parse(new string(' ', 512 * 1024 + 1)));
    }

    /// <summary>Builds the execution budget for isolated request measurement assertions.</summary>
    private static AgentExecutionBudget Budget(IAgentRequestTokenCounter counter) => AgentExecutionBudget.Start(
        new(1, TimelineFactReviewOptions.OutputTokens, TimeSpan.FromSeconds(90))
        {
            InputBudget = new(TimelineFactReviewOptions.ContextTokens, TimelineFactReviewOptions.SafetyTokens) { Counter = counter }
        });

    /// <summary>Measures the actual payload and schema without sending, reserving budget, or reporting usage.</summary>
    [Fact]
    public async Task Actual_native_no_send_counts_payload_and_schema_and_never_reserves_or_accounts_usage()
    {
        var request = TimelineFactGuidedReviewContract.Prepare(new { original = Literal });
        Assert.Empty(request.Tools);
        Assert.IsType<NoneChatToolMode>(request.Options.ChatOptions.ToolMode);
        Assert.Equal(4096, request.Options.ChatOptions.MaxOutputTokens);
        Assert.Equal(1050000, TimelineFactReviewOptions.ContextTokens);
        Assert.Equal(922000, TimelineFactReviewOptions.AvailableInputTokens);
        Assert.Equal(2048, TimelineFactReviewOptions.SafetyTokens);
        Assert.Equal(12288, TimelineFactReviewOptions.ContinuationReserveUnits);
        var counter = new TimelineFactReviewRequestCounter();
        using var usage = AgentCostSession.Start();
        using var budget = Budget(counter);
        var small = await TimelineFactOptimizationAgent.MeasureGuidedAsync(request, counter, default);
        Assert.True(small > 0);
        Assert.Equal(small, counter.Measurement);
        Assert.Equal(small, counter.LastInputCost);
        var large = TimelineFactGuidedReviewContract.Prepare(new { original = Literal, extra = new string('x', 1024) });
        var largerPayload = await TimelineFactOptimizationAgent.MeasureGuidedAsync(large, counter, default);
        Assert.True(largerPayload > small);
        var schema = JsonNode.Parse(TimelineFactGuidedReviewContract.Schema.GetRawText())!;
        schema["description"] = new string('s', 2048);
        var chat = CustomOpenAIClient.StrictJsonSchemaOptions(JsonSerializer.SerializeToElement(schema), "timeline_fact_guided_review");
        chat.MaxOutputTokens = 4096;
        chat.ToolMode = ChatToolMode.None;
        CustomOpenAIClient.RequireSearchResponseAdmission(chat, TimelineFactGuidedReviewContract.ValidateResponse);
        var largerSchema = request with { Options = new()
        {
            ChatOptions = chat, SerializerOptions = request.Options.SerializerOptions,
            ValidateResponse = request.Options.ValidateResponse, InvalidResult = request.Options.InvalidResult
        } };
        var schemaCost = await TimelineFactOptimizationAgent.MeasureGuidedAsync(largerSchema, counter, default);
        Assert.True(schemaCost > small);
        Assert.Equal(small, await TimelineFactOptimizationAgent.MeasureGuidedAsync(request, counter, default));
        Assert.Equal(0, budget.ProviderCallCount);
        Assert.Equal(0, usage.GetSnapshot().Totals.CallCount);
        Assert.Equal(0, usage.GetSnapshot().Totals.InFlightCallCount);
        // Success requires the ACTUAL rejecting counter; reaching the unconditional NoSendClient
        // leaf would instead throw. The counted SDK request includes schema and native messages.
        Assert.True(counter.CountTokens([new(ChatRole.User, "after measurement")], new() { MaxOutputTokens = 4096 }, default) > 0);
    }

    /// <summary>Rejects a missing or mismatched counter before native measurement or budget accounting.</summary>
    [Fact]
    public async Task Missing_or_wrong_ambient_counter_is_rejected_before_measurement_send_or_usage()
    {
        var request = TimelineFactGuidedReviewContract.Prepare(new { original = Literal });
        var counter = new TimelineFactReviewRequestCounter();
        using var usage = AgentCostSession.Start();
        await Assert.ThrowsAsync<InvalidOperationException>(() => TimelineFactOptimizationAgent.MeasureGuidedAsync(request, counter, default));
        using var budget = Budget(new TimelineFactReviewRequestCounter());
        await Assert.ThrowsAsync<InvalidOperationException>(() => TimelineFactOptimizationAgent.MeasureGuidedAsync(request, counter, default));
        Assert.Null(counter.Measurement);
        Assert.Equal(0, budget.ProviderCallCount);
        Assert.Equal(0, usage.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Checks that cancellation stops measurement without sending or consuming budget.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_stops_measurement_without_send_or_consumption(bool ambientCanceled)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var counter = new TimelineFactReviewRequestCounter();
        using var usage = AgentCostSession.Start();
        using var budget = AgentExecutionBudget.Start(new(1, 4096, TimeSpan.FromSeconds(90))
        {
            InputBudget = new(128000, 2048) { Counter = counter }
        }, ambientCanceled ? cancellation.Token : default);
        var request = TimelineFactGuidedReviewContract.Prepare(new { original = Literal });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TimelineFactOptimizationAgent.MeasureGuidedAsync(
            request, counter, ambientCanceled ? default : cancellation.Token));
        Assert.Null(counter.Measurement);
        Assert.Equal(0, budget.ProviderCallCount);
        Assert.Equal(0, usage.GetSnapshot().Totals.CallCount);
        Assert.True(counter.CountTokens([new(ChatRole.User, "finally released measurement")], new() { MaxOutputTokens = 4096 }, default) > 0);
    }

    /// <summary>Requires a snapshot-copy limit to fail measurement rather than returning a successful count.</summary>
    [Fact]
    public async Task Actual_native_snapshot_copy_bound_is_not_disguised_as_a_successful_measurement()
    {
        var request = TimelineFactGuidedReviewContract.Prepare(new { original = new string('x', 1024 * 1024) });
        var counter = new TimelineFactReviewRequestCounter();
        using var budget = Budget(counter);
        using var usage = AgentCostSession.Start();
        await Assert.ThrowsAsync<AgentInputBudgetException>(() => TimelineFactOptimizationAgent.MeasureGuidedAsync(request, counter, default));
        Assert.Null(counter.Measurement);
        Assert.Equal(0, budget.ProviderCallCount);
        Assert.Equal(0, usage.GetSnapshot().Totals.CallCount);
    }

    /// <summary>Applies limits to serialized UTF-8 wire and request envelope rather than character counts.</summary>
    [Fact]
    public void Preparation_bounds_the_actual_serialized_envelope_and_complete_wire_not_character_counts()
    {
        var envelope = new { original = Literal };
        var request = TimelineFactGuidedReviewContract.Prepare(envelope);
        var payloadBytes = Encoding.UTF8.GetByteCount(request.Payload);
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Prepare(envelope,
            new() { MaximumCaptureBytes = payloadBytes - 1 }));
        // Payload fits, but instructions + exact schema + wire framing do not.
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedReviewContract.Prepare(envelope,
            new() { MaximumCaptureBytes = payloadBytes + 32 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineFactGuidedReviewContract.Prepare(envelope,
            new() { MaximumCaptureBytes = 8 * 1024 * 1024 + 1 }));
    }

    /// <summary>Keeps parsing, native return, and measurement separate from issuing proof or installing state.</summary>
    [Fact]
    public async Task Parsing_native_return_and_measurement_do_not_issue_publish_consume_or_install_state()
    {
        var identity = new TimelineFactGuidedIdentity(Owner, new(Fact, Output, Owner), 4, "source", "Draft", DateTime.UnixEpoch,
            Owner, 1, Output, 2, 1, "result", null, null, null, new(1, 0, "Completed"));
        var baseline = new TimelineFactGuidedBaseline(identity, [Fact]);
        using var store = new TimelineFactGuidedSessionStore(1, TimeSpan.FromMinutes(10));
        var handle = store.Register(baseline);
        using var operation = Assert.IsType<TimelineFactGuidedOperation>(store.ReserveOperation(handle, baseline, 0, baseline.CandidateIds[0]));
        var before = store.GetProgress(handle, baseline);
        var anchor = new TimelineFactGuidedAnchor(handle.Id, baseline, []);
        var previous = TimelineFactGuidedEffectiveState.Empty(anchor);
        using var provider = new Provider(Wire(true));
        var parsed = await RunNative(provider);
        Assert.IsType<TimelineFactGuidedReviewResult>(parsed);
        _ = TimelineFactGuidedReviewContract.Parse(Wire());
        var counter = new TimelineFactReviewRequestCounter();
        using var budget = Budget(counter);
        _ = await TimelineFactOptimizationAgent.MeasureGuidedAsync(TimelineFactGuidedReviewContract.Prepare(new { original = Literal }), counter, default);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(store.GetProgress(handle, baseline)));
        Assert.True(operation.IsLive);
        Assert.Empty(previous.Responses);
        Assert.Empty(previous.Catalogue);
        Assert.Empty(previous.ActiveOutputs);
        Assert.Null(store.ReserveOperation(handle, baseline, operation.Version, baseline.CandidateIds[0]));
        Assert.DoesNotContain(typeof(TimelineFactGuidedReviewResult).GetProperties(), p =>
            p.Name is "Ready" or "Validated" or "Admitted" or "Delivered");
        // No DbContext, evidence resolver, trusted-outcome factory or EffectiveState.Issue adapter
        // is a dependency of this boundary. Parsed/constructible references are not capabilities.
    }
}
