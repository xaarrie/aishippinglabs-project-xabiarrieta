using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using Xunit;
namespace ProjectTimeline.Tests;
public sealed partial class NativeRefusalIndependentProbes
{
    public static IEnumerable<object?[]> NativeCases()
    {
        foreach(var after in new[]{false,true})foreach(var text in new[]{false,true}){
            yield return[after,text,"stop",true,"ResponseRefused"];
            yield return[after,text,"content_filter",false,"ResponseRefused"];
            yield return[after,text,"length",false,"ResponseTruncated"];
            yield return[after,text,"length",true,"ResponseTruncated"];
            foreach(var finish in new object?[]{null,"unknown_finish",17,"function_call"})yield return[after,text,finish,false,"ResponseEnvelope"];
        }
    }
    [Theory,MemberData(nameof(NativeCases))]
    public async Task Native_metadata_precedes_text_and_schema_guards(bool after,bool text,object? finish,bool refusal,string diagnostic)
    {
        await using var f=await TimelineFactReviewFixture.CreateAsync();var fact=await f.AcceptAsync("Alice owns delivery.","alice");
        using var wire=new Wire((turn,request)=>{
            if(after&&turn==1)return Tool();if(after)Evidence(request,fact.Id);
            return Envelope(finish,text?Private:null,refusal?Private:null);});
        var operation=Create(f,wire);var before=await State(f);
        var error=await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(()=>operation.Agent.RunAsync("alice",default,operation.Citations));
        Assert.Equal(diagnostic,Assert.IsType<TimelineFactProviderException>(error.InnerException).DiagnosticCode);
        Assert.Equal("Fact information synthesis unavailable or invalid.",error.Message);
        Assert.Equal(diagnostic,operation.Capture.FailureDiagnostic!.Reason);
        Assert.Equal(after?2:1,wire.Requests.Count);Assert.Equal(after,operation.Citations.Snapshot.Available is not null);
        Assert.Null(operation.Citations.Snapshot.Observed);NoPublication(operation.Capture,operation.Citations,error);
        Assert.Equal(before,await State(f));Assert.False(f.Db.ChangeTracker.HasChanges());
    }
    public static IEnumerable<object[]> InvalidToolCases()
    {
        foreach(var after in new[]{false,true})foreach(var kind in new[]{"unknown-name","mixed-text","duplicate-id","empty-id","no-calls","stop-with-call"})yield return[after,kind];
    }
    [Theory,MemberData(nameof(InvalidToolCases))]
    public async Task Invalid_tool_batch_is_rejected_before_dispatch(bool after,string kind)
    {
        await using var f=await TimelineFactReviewFixture.CreateAsync();var fact=await f.AcceptAsync("Alice owns delivery.","alice");
        using var wire=new Wire((turn,request)=>{
            if(after&&turn==1)return Tool();if(after)Evidence(request,fact.Id);return Tool(kind);});
        var operation=Create(f,wire);var before=await State(f);
        var error=await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(()=>operation.Agent.RunAsync("alice",default,operation.Citations));
        Assert.Equal("ResponseEnvelope",Assert.IsType<TimelineFactProviderException>(error.InnerException).DiagnosticCode);
        Assert.Equal(after?2:1,wire.Requests.Count);Assert.Equal(after,operation.Citations.Snapshot.Available is not null);
        NoPublication(operation.Capture,operation.Citations,error);Assert.Equal(before,await State(f));
    }
    [Fact]
    public async Task Already_admitted_call_id_cannot_be_reused()
    {
        await using var f=await TimelineFactReviewFixture.CreateAsync();var fact=await f.AcceptAsync("Alice owns delivery.","alice");
        using var wire=new Wire((turn,request)=>{if(turn==1)return Tool();Evidence(request,fact.Id);return Tool("reused-id");});
        var operation=Create(f,wire);var before=await State(f);
        var error=await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(()=>operation.Agent.RunAsync("alice",default,operation.Citations));
        Assert.Equal("ResponseEnvelope",Assert.IsType<TimelineFactProviderException>(error.InnerException).DiagnosticCode);
        Assert.Equal(2,wire.Requests.Count);NoPublication(operation.Capture,operation.Citations,error);Assert.Equal(before,await State(f));
    }
    [Fact]
    public async Task Raw_tool_budget_is_debited_before_any_batch_dispatch()
    {
        await using var f=await TimelineFactReviewFixture.CreateAsync();await f.AcceptAsync("Alice owns delivery.","alice");
        using var wire=new Wire((_,_)=>Tool("two-distinct"));var operation=Create(f,wire,new(maxToolCalls:1));var before=await State(f);
        var error=await Assert.ThrowsAsync<TimelineFactBudgetExceededException>(()=>operation.Agent.RunAsync("alice",default,operation.Citations));
        Assert.Single(wire.Requests);Assert.Null(operation.Citations.Snapshot.Available);
        NoPublication(operation.Capture,operation.Citations,error);Assert.Equal(before,await State(f));
    }
}
