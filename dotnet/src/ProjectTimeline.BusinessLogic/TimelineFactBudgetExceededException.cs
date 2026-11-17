namespace ProjectTimeline.BusinessLogic;

/// <summary>Non-sensitive terminal signal; no evidence is carried by this exception.</summary>
public sealed class TimelineFactBudgetExceededException() : TimelineFactProviderException("BudgetExceeded");
