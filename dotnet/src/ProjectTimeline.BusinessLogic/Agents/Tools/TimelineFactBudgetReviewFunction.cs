using Microsoft.Extensions.AI;

namespace ProjectTimeline.BusinessLogic.Agents.Tools;

/// <summary>Wraps a review tool with native budget admission while preserving its schema and successful SDK results.</summary>
internal sealed class TimelineFactBudgetReviewFunction : DelegatingAIFunction
{
    private readonly TimelineFactReviewTools tools;
    private readonly bool search;

    /// <summary>Registers the wrapper as the owner of the inner tool's declaration.</summary>
    internal TimelineFactBudgetReviewFunction(AIFunction inner, TimelineFactReviewTools tools, bool search) : base(inner)
    {
        this.tools = tools;
        this.search = search;
        TimelineFactInformationTools.RegisterOwnedDeclaration(this, inner);
    }

    /// <summary>Invokes the registered tool and translates eligible budget failures into evidence-free control replies.</summary>
    protected override async ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments,
        CancellationToken cancellationToken)
    {
        var previousInvocation = tools.NativeReviewInvocation;
        tools.NativeReviewInvocation = true;
        try
        {
            if (search)
            {
                // Tell the inner tool that this native search attempt has already been counted.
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
            if (search)
                tools.NativeSearchAdmitted = false;

            tools.NativeReviewInvocation = previousInvocation;
        }
    }
}
