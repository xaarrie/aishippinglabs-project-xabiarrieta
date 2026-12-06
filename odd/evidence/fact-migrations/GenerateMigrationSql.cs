using System;
using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectTimeline.DataAccessLogic;

internal static class GenerateMigrationSql
{
    private static void Main(string[] args)
    {
        using var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused",
                x => x.MigrationsAssembly("ProjectTimeline.Database")).Options);
        if (db.Database.HasPendingModelChanges())
            throw new InvalidOperationException("Model and migration snapshot differ.");
        var sql = db.GetService<IMigrator>().GenerateScript(
            "20261026000100_ExtractionGenerationFeedback",
            "20261026000400_FactClarificationAudit", MigrationsSqlGenerationOptions.NoTransactions);
        File.WriteAllText(args[0], sql);
        Console.WriteLine("Generated offline 00100 -> 00400 SQL; no database connection or seeding.");
    }
}
