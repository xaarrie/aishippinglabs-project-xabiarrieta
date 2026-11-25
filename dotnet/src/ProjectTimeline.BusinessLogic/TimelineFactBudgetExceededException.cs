namespace ProjectTimeline.BusinessLogic;

/// <summary>Signals a terminal budget violation without carrying source evidence.</summary>
public sealed class TimelineFactBudgetExceededException() : TimelineFactProviderException("BudgetExceeded");
