namespace ProjectTimeline.UI.WebApi;

/// <summary>Supplies only the inner Development transport; the sanitizing boundary always wraps it.</summary>
public sealed record LogfireDevelopmentTransport(Func<HttpMessageHandler> CreateHandler);
