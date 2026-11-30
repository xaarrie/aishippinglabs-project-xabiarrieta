using System.Runtime.CompilerServices;

// Let the test assembly exercise internal components without making them public API.
[assembly: InternalsVisibleTo("ProjectTimeline.Tests")]
[assembly: InternalsVisibleTo("ProjectTimeline.JudgeTestRunner")]
