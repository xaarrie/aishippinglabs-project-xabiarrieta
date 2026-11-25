using System.Runtime.CompilerServices;

// Share internal data-access contracts with the business layer and tests without making them public.
[assembly: InternalsVisibleTo("ProjectTimeline.BusinessLogic")]
[assembly: InternalsVisibleTo("ProjectTimeline.Tests")]
