using Microsoft.Extensions.AI;

namespace ProjectTimeline.BusinessLogic.Agents.Tools;

// Keep successful SDK results and schemas intact; control replies are evidence-free.
internal sealed class TimelineFactBudgetReviewFunction : DelegatingAIFunction
{
    private readonly TimelineFactReviewTools tools;
    private readonly bool search;
    internal TimelineFactBudgetReviewFunction(AIFunction inner, TimelineFactReviewTools tools, bool search) : base(inner)
    {
        this.tools = tools; this.search = search;
        TimelineFactInformationTools.RegisterOwnedDeclaration(this, inner);
    }
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var previousInvocation = tools.NativeReviewInvocation;
        tools.NativeReviewInvocation = true;
        try
        {
            if (search)
            {
                await tools.Operation.AdmitNativeSearchAsync(cancellationToken);
                tools.NativeSearchAdmitted = true;
            }
            return await InnerFunction.InvokeAsync(arguments, cancellationToken);
        }
        catch (TimelineFactBudgetExceededException error)
        {
            tools.Operation.RememberFailure(error);
            return tools.BudgetControlOrThrow(error);
        }
        finally
        {
            if (search) tools.NativeSearchAdmitted = false;
            tools.NativeReviewInvocation = previousInvocation;
        }
    }
}
