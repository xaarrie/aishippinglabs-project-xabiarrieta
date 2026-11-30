namespace ProjectTimeline.JudgeTestRunner.Additional;

/// <summary>Associates authored data, the actual production request, and its admitted outcome.</summary>
internal sealed record AdditionalCapture<TAuthored, TRuntime, TResponse>(TAuthored AuthoredInput, TRuntime RuntimeInput, TResponse Response);
