using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProjectTimeline.EvaluationLabeler;
using Xunit;
using Xunit.Abstractions;

namespace ProjectTimeline.Tests;

/// <summary>Checks label persistence, strict dataset and CSV validation, and safe save diagnostics.</summary>
/// <param name="output">xUnit output used to report safe diagnostic classifications.</param>
public sealed class EvaluationLabelerTests(ITestOutputHelper output)
{
    /// <summary>Checks that a Bad click writes a durable CSV even before a category is selected.</summary>
    [Fact]
    public void OneClickBadCreatesDurableCsv()
    {
        var fixture = new LabelerFixture();
        using var store = new LabelStore(fixture.Load(), fixture.Labels);
        var saved = SaveWithDiagnostic(store, 0, "Bad", "uncategorized", 0);
        Assert.Equal(1, saved.Revision);
        Assert.True(File.Exists(fixture.Labels), "A confirmed one-click label must exist on disk.");
        Assert.Contains("uncategorized", File.ReadAllText(fixture.Labels));
        Assert.Equal(1, store.Snapshot.Pending);
    }

    /// <summary>Checks that ordinary metadata remains suitable for joining the CSV back to the original JSONL.</summary>
    [Fact]
    public void OrdinaryMetadataExportsUnchangedForDirectJsonlIdentityJoin()
    {
        var f = new LabelerFixture();
        f.WriteRows(LabelerFixture.Row(1, "Which record is correct?"));
        var data = f.Load();
        using var store = new LabelStore(data, f.Labels);
        SaveWithDiagnostic(store, 0, "Good", "", 0);
        // These deliberately delimiter-free values need no CSV unescaping beyond their quotes.
        var cells = File.ReadLines(f.Labels).ElementAt(1).Split(',').Select(cell => cell.Trim('"')).ToArray();
        Assert.Equal(data.Records[0].RunId, cells[2]);
        Assert.Equal(data.Records[0].ScenarioId, cells[3]);
        Assert.Equal(data.Records[0].Question, cells[5]);
        Assert.Single(data.Records, record => record.RunId == cells[2] && record.ScenarioId == cells[3]);
    }

    /// <summary>Checks lossless restart with opaque IDs, duplicate questions, Unicode, and quoted multiline values.</summary>
    [Fact]
    public void RestartRoundTripsOpaqueIdsUnicodeQuotedMultilineMetadataAndDuplicateQuestions()
    {
        var f = new LabelerFixture();
        var question = "\t=SUM(1,2)\r\n\"quoted\" café 日本語\nline";
        f.WriteRows(LabelerFixture.Row(1, question, run: "'=run,\r\nα"), LabelerFixture.Row(2, question));
        var data = f.Load();
        using (var store = new LabelStore(data, f.Labels))
        {
            SaveWithDiagnostic(store, 0, "Bad", "uncategorized", 0);
            Assert.Equal(1, store.Snapshot.Resume(data));
            SaveWithDiagnostic(store, 1, "Good", "", 0);
            Assert.Equal(0, store.Snapshot.Resume(data));
        }
        var csv = File.ReadAllText(f.Labels);
        Assert.StartsWith("\"version\",\"datasetSha256\"", csv);
        Assert.Contains("'\t=SUM", csv);
        Assert.DoesNotContain("Full answer", csv);
        using var resumed = new LabelStore(data, f.Labels);
        Assert.Equal(2, resumed.Snapshot.Labeled);
        Assert.Equal("Bad", resumed.Snapshot.Labels[0].Label);
        Assert.Equal("Good", resumed.Snapshot.Labels[1].Label);
        Assert.Equal(0, resumed.Snapshot.Resume(data));
        SaveWithDiagnostic(resumed, 0, "Bad", "wrong-citation", 1);
        Assert.Equal(0, resumed.Snapshot.Pending);
        SaveWithDiagnostic(resumed, 0, "Good", "", 2);
        Assert.Equal("", resumed.Snapshot.Labels[0].FailureCategory);
        Assert.Equal(3, resumed.Snapshot.Labels[0].Revision);
    }

    /// <summary>Checks selective escaping of spreadsheet-sensitive cells and continued readability of legacy-prefixed CSV.</summary>
    [Theory]
    [InlineData("café 日本語, \"quoted\"\r\nnext", "café 日本語, \"quoted\"\r\nnext")]
    [InlineData("  ordinary text", "  ordinary text")]
    [InlineData("'literal", "''literal")]
    [InlineData("''literal", "'''literal")]
    [InlineData("=SUM(1,2)", "'=SUM(1,2)")]
    [InlineData("+formula", "'+formula")]
    [InlineData("-formula", "'-formula")]
    [InlineData("@formula", "'@formula")]
    [InlineData(" \t=formula", "' \t=formula")]
    [InlineData("\ttext", "'\ttext")]
    [InlineData("\rtext", "'\rtext")]
    [InlineData("\ntext", "'\ntext")]
    [InlineData(" \u0001text", "' \u0001text")]
    public void MetadataEscapesOnlyUnsafeCellsAndResumesLegacyPrefixedVersionOne(string value, string encoded)
    {
        var f = new LabelerFixture();
        f.WriteRows(LabelerFixture.Row(1, value, run: value, scenario: value), LabelerFixture.Row(2));
        var data = f.Load();
        Annotation first;
        Annotation second;
        using (var store = new LabelStore(data, f.Labels))
        {
            first = SaveWithDiagnostic(MetadataSavePhase.First, () => store.Save(0, "Bad", "wrong-citation", 0), output.WriteLine);
            second = SaveWithDiagnostic(MetadataSavePhase.Second, () => store.Save(1, "Good", "", 0), output.WriteLine);
        }
        Assert.Contains(AnnotationCsvRow(data, 0, encoded, encoded, encoded, first), File.ReadAllText(f.Labels));
        using (var resumed = new LabelStore(data, f.Labels))
        {
            Assert.Equal(first, resumed.Snapshot.Labels[0]);
            Assert.Equal(second, resumed.Snapshot.Labels[1]);
        }
        // Simulate the previous version-1 writer: every text cell carried an extra apostrophe.
        var header = File.ReadLines(f.Labels).First() + "\r\n";
        var legacy = header + AnnotationCsvRow(data, 0, "'" + value, "'" + value, "'" + value, first)
            + AnnotationCsvRow(data, 1, "'" + data.Records[1].RunId, "'" + data.Records[1].ScenarioId,
                "'" + data.Records[1].Question, second);
        File.WriteAllText(f.Labels, legacy, Dataset.StrictUtf8);
        using (var resumed = new LabelStore(data, f.Labels))
        {
            Assert.Equal(first, resumed.Snapshot.Labels[0]);
            Assert.Equal(second, resumed.Snapshot.Labels[1]);
            SaveWithDiagnostic(MetadataSavePhase.Legacy, () => resumed.Save(0, "Good", "", first.Revision), output.WriteLine);
        }
        using var migrated = OpenMigratedWithDiagnostic(() => new LabelStore(data, f.Labels), output.WriteLine);
        Assert.Equal("", migrated.Snapshot.Labels[0].FailureCategory);
        Assert.Equal(first.Revision + 1, migrated.Snapshot.Labels[0].Revision);
        Assert.Equal(second, migrated.Snapshot.Labels[1]);
    }

    /// <summary>Opens a migrated store and reports only the safe diagnostic for a failed open.</summary>
    private static LabelStore OpenMigratedWithDiagnostic(Func<LabelStore> open, Action<string> report)
    {
        var thread = Environment.CurrentManagedThreadId;
        var failures = new List<string>();
        void Observe(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            if (Environment.CurrentManagedThreadId == thread && args.Exception is IOException error)
                failures.Add($"{error.GetType().Name}:0x{error.HResult:X8}");
        }
        AppDomain.CurrentDomain.FirstChanceException += Observe;
        try { return open(); }
        catch
        {
            // Capture no file names, exception messages, dataset contents or user data.
            report("Migrated-store open IO diagnostics: " + string.Join(", ", failures));
            throw;
        }
        finally { AppDomain.CurrentDomain.FirstChanceException -= Observe; }
    }

    /// <summary>Rejects unsafe metadata without a protective prefix and preserves the existing label CSV.</summary>
    [Theory]
    [InlineData("=SUM(1,2)")]
    [InlineData("+formula")]
    [InlineData("-formula")]
    [InlineData("@formula")]
    [InlineData(" \t=formula")]
    [InlineData("\ttext")]
    [InlineData("\rtext")]
    [InlineData("\ntext")]
    [InlineData(" \u0001text")]
    public void UnprefixedUnsafeMetadataIsRejectedWithoutOverwritingLabels(string value)
    {
        foreach (var column in new[] { 2, 3, 5 })
        {
            var f = new LabelerFixture();
            f.WriteRows(LabelerFixture.Row(1, value, run: value, scenario: value));
            var data = f.Load();
            using (var store = new LabelStore(data, f.Labels)) SaveWithDiagnostic(store, 0, "Good", "", 0);
            var header = File.ReadLines(f.Labels).First() + "\r\n";
            string[] cells = ["1", data.Sha256, "'" + value, "'" + value, "1", "'" + value,
                "Good", "", "1", "2026-11-02T00:00:00.0000000+00:00"];
            cells[column] = value;
            File.WriteAllText(f.Labels, header + CsvLine(cells), Dataset.StrictUtf8);
            var bytes = File.ReadAllBytes(f.Labels);
            var ex = Assert.Throws<LabelerException>(() => new LabelStore(data, f.Labels));
            Assert.Equal("csv-metadata", ex.Code);
            Assert.Equal(2, ex.Line);
            Assert.Equal(bytes, File.ReadAllBytes(f.Labels));
        }
    }

    /// <summary>Checks that diagnostics retain the original failure classification without leaking file or data details.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveDiagnosticRetainsOnlySafeClassificationAndOriginalFailure(bool permission)
    {
        const string privateContent = "synthetic-private-path/private.csv,private-content";
        var f = new LabelerFixture();
        var fail = false;
        var lines = new List<string>();
        using var store = new LabelStore(f.Load(), f.Labels, (source, target) =>
        {
            // Noise must not be mistaken for this synchronous Save's original failure.
            void OtherThreadNoise()
            {
                var otherThread = new Thread(() =>
                {
                    try { throw new IOException(privateContent, unchecked((int)0x81234567)); }
                    catch (IOException) { }
                });
                otherThread.Start();
                otherThread.Join();
            }
            if (fail)
            {
                try
                {
                    if (permission) throw new UnauthorizedAccessException(privateContent);
                    throw new IOException(privateContent, unchecked((int)0x80070020));
                }
                finally { OtherThreadNoise(); }
            }
            OtherThreadNoise();
            // Even an observed, handled IO exception must not produce output on success.
            try { throw new IOException(privateContent); }
            catch (IOException) { }
            File.Move(source, target, true);
        });
        SaveWithDiagnostic(MetadataSavePhase.First, () => store.Save(0, "Good", "", 0), lines.Add);
        Assert.Empty(lines);
        var before = store.Snapshot;
        var bytes = File.ReadAllBytes(f.Labels);
        fail = true;
        LabelerException? original = null;
        Annotation Save()
        {
            try { return store.Save(0, "Bad", "other", 1); }
            catch (LabelerException ex) { original = ex; throw; }
        }
        var failure = Assert.Throws<LabelerException>(() => SaveWithDiagnostic(MetadataSavePhase.Second, Save, lines.Add));
        Assert.Same(original, failure);
        Assert.True(failure.StackTrace?.Contains("LabelStore.Save", StringComparison.Ordinal) == true,
            "The original Save stack must survive diagnostic reporting.");
        Assert.Equal("save-failed", failure.Code);
        Assert.Equal(503, failure.Status);
        Assert.Same(before, store.Snapshot);
        Assert.True(bytes.SequenceEqual(File.ReadAllBytes(f.Labels)), "The target must remain unchanged.");
        Assert.Empty(System.IO.Directory.GetFiles(f.Directory, "*.tmp"));
        var expected = permission ? "metadata-second-save UnauthorizedAccessException 0x80070005 Unknown"
            : "metadata-second-save IOException 0x80070020 Unknown";
        Assert.True(lines.SequenceEqual([expected]), "Only the fixed phase and allowlisted classification may be logged.");
        Assert.True(lines.All(line => !line.Contains("private", StringComparison.Ordinal)), "Private content must not be logged.");
    }

    /// <summary>Checks that save diagnostics allowlist the real move site and do not carry across separate saves.</summary>
    [Fact]
    public void SaveDiagnosticAllowListsRealBclMoveAndEndsWithEachSave()
    {
        var f = new LabelerFixture();
        var missing = System.IO.Path.Combine(f.Directory, "synthetic-private-missing.csv");
        var fail = false;
        var lines = new List<string>();
        using var store = new LabelStore(f.Load(), f.Labels, (source, target) =>
            File.Move(fail ? missing : source, target, true));
        SaveWithDiagnostic(MetadataSavePhase.General, () => store.Save(0, "Good", "", 0), lines.Add);
        Assert.Empty(lines);
        var before = store.Snapshot;
        var bytes = File.ReadAllBytes(f.Labels);
        fail = true;
        LabelerException? original = null;
        Annotation Save()
        {
            try { return store.Save(0, "Bad", "other", 1); }
            catch (LabelerException ex) { original = ex; throw; }
        }
        var failure = Assert.Throws<LabelerException>(() => SaveWithDiagnostic(MetadataSavePhase.General, Save, lines.Add));
        Assert.Same(original, failure);
        Assert.True(failure.StackTrace?.Contains("LabelStore.Save", StringComparison.Ordinal) == true,
            "The original Save stack must survive diagnostic reporting.");
        Assert.Equal("save-failed", failure.Code);
        Assert.Equal(503, failure.Status);
        Assert.Same(before, store.Snapshot);
        Assert.True(bytes.SequenceEqual(File.ReadAllBytes(f.Labels)), "The target must remain unchanged.");
        Assert.Empty(System.IO.Directory.GetFiles(f.Directory, "*.tmp"));
        const string expected = "labeler-save FileNotFoundException 0x80070002 File.Move";
        Assert.True(lines.SequenceEqual([expected]), "Only the fixed phase and allowlisted classification may be logged.");
        Assert.True(lines.All(line => !line.Contains("synthetic-private", StringComparison.Ordinal)),
            "Private path, message and stack operands must not be logged.");
        Assert.Throws<FileNotFoundException>(() => File.Move(missing, f.Labels, true));
        Assert.True(lines.SequenceEqual([expected]), "An IO failure outside the Save interval must not add output.");
        fail = false;
        SaveWithDiagnostic(MetadataSavePhase.General, () => store.Save(0, "Bad", "other", 1), lines.Add);
        Assert.True(lines.SequenceEqual([expected]), "A subsequent successful Save must not add output.");
    }

    /// <summary>Saves an annotation under the diagnostic wrapper with normal fixture output.</summary>
    private Annotation SaveWithDiagnostic(LabelStore store, int record, string label, string category, long expectedRevision)
        => SaveWithDiagnostic(MetadataSavePhase.General, () => store.Save(record, label, category, expectedRevision), output.WriteLine);

    /// <summary>Identifies which save operation produced a diagnostic.</summary>
    private enum MetadataSavePhase { First, Second, Legacy, General }

    /// <summary>Runs a save while observing the original failure before cleanup can obscure it.</summary>
    private static Annotation SaveWithDiagnostic(MetadataSavePhase phase, Func<Annotation> save, Action<string> writeLine)
    {
        var thread = Thread.CurrentThread.ManagedThreadId;
        var active = true;
        var observing = false;
        string? classification = null;
        void Observe(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            if (!active || observing || Thread.CurrentThread.ManagedThreadId != thread) return;
            // Freeze before LabelStore's finally: a cleanup exception must not replace the cause.
            if (args.Exception is LabelerException) { active = false; return; }
            if (args.Exception is not IOException and not UnauthorizedAccessException) return;
            observing = true;
            try
            {
                var type = args.Exception switch
                {
                    UnauthorizedAccessException => "UnauthorizedAccessException",
                    FileNotFoundException => "FileNotFoundException",
                    DirectoryNotFoundException => "DirectoryNotFoundException",
                    DriveNotFoundException => "DriveNotFoundException",
                    PathTooLongException => "PathTooLongException",
                    EndOfStreamException => "EndOfStreamException",
                    _ => "IOException"
                };
                var operation = "Unknown";
                // Inspect method identities only; never format a stack or use exception text.
                foreach (var frame in new StackTrace(args.Exception, false).GetFrames())
                {
                    var method = frame.GetMethod();
                    var owner = method?.DeclaringType == typeof(File) ? "File"
                        : method?.DeclaringType == typeof(FileStream) ? "FileStream"
                        : method?.DeclaringType == typeof(StreamWriter) ? "StreamWriter" : null;
                    var name = method?.Name switch
                    {
                        ".ctor" => "Open",
                        "Move" or "Flush" or "Write" or "Open" or "Read" or "ReadAllBytes" or "Delete" => method.Name,
                        _ => null
                    };
                    if (owner is null || name is null) continue;
                    operation = owner + "." + name;
                    break;
                }
                classification = $"{type} 0x{args.Exception.HResult:X8} {operation}";
            }
            catch { /* Observation must never affect Save, including recursive observer failures. */ }
            finally { observing = false; }
        }
        AppDomain.CurrentDomain.FirstChanceException += Observe;
        try { return save(); }
        catch (LabelerException)
        {
            active = false;
            var fixedPhase = phase switch
            {
                MetadataSavePhase.First => "metadata-first-save",
                MetadataSavePhase.Second => "metadata-second-save",
                MetadataSavePhase.Legacy => "metadata-legacy-save",
                MetadataSavePhase.General => "labeler-save",
                _ => "Unknown"
            };
            try { writeLine($"{fixedPhase} {classification ?? "Unknown 0x00000000 Unknown"}"); }
            catch { /* A diagnostic sink failure must not replace the original exception. */ }
            throw;
        }
        finally
        {
            active = false;
            AppDomain.CurrentDomain.FirstChanceException -= Observe;
        }
    }

    /// <summary>Builds a CSV row from the dataset identity, record metadata, and saved annotation.</summary>
    private static string AnnotationCsvRow(Dataset data, int index, string run, string scenario, string question, Annotation a)
        => CsvLine("1", data.Sha256, run, scenario, data.Records[index].Ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture),
            question, a.Label, a.FailureCategory, a.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            a.UpdatedUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    /// <summary>Quotes and joins fixture cells in the format expected by the CSV reader.</summary>
    private static string CsvLine(params string[] cells)
        => string.Join(",", cells.Select(cell => "\"" + cell.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"")) + "\r\n";

    /// <summary>Pins dataset identity to exact input bytes, including a byte order mark.</summary>
    [Fact]
    public void DatasetUsesExactBytesIncludingBomNotQuestionInputHash()
    {
        var f = new LabelerFixture();
        var row = LabelerFixture.Row(1, content: new string('x', 45001));
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(row + "\r\n")).ToArray();
        File.WriteAllBytes(f.Input, bytes);
        var data = f.Load();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), data.Sha256);
        Assert.Equal(45001, data.Records[0].Content!.Length);
        Assert.Contains("Saved trace", data.Records[0].Detail("messages"));
        Assert.Equal("Partial", data.Records[0].ResearchStatus);
    }

    /// <summary>Checks safe line-specific error codes for malformed JSONL rows.</summary>
    [Theory]
    [InlineData("{}", "input-required-runId")]
    [InlineData("[]", "input-object")]
    [InlineData("{", "input-json")]
    [InlineData("", "input-json")]
    public void MalformedRowsFailClosedWithSafeLineCode(string row, string code)
    {
        var f = new LabelerFixture();
        f.WriteRows(LabelerFixture.Row(1), row);
        var ex = Assert.Throws<LabelerException>(() => f.Load());
        Assert.Equal(code, ex.Code);
        Assert.Equal(2, ex.Line);
        Assert.DoesNotContain("Same question", ex.Message);
        Assert.False(File.Exists(f.Labels));
    }

    /// <summary>Rejects missing, wrongly typed, and duplicate properties in required record fields.</summary>
    [Theory]
    [InlineData("\"ordinal\":1", "\"ordinal\":\"1\"", "input-ordinal")]
    [InlineData("\"question\":\"Same question\"", "\"question\":null", "input-required-question")]
    [InlineData("\"content\":\"Full answer\"", "\"content\":null", "input-content")]
    [InlineData("\"outcome\":\"Returned\"", "\"outcome\":null", "input-required-outcome")]
    [InlineData("\"status\":\"Partial\"", "\"status\":\"Partial\",\"status\":\"Complete\"", "input-duplicate-property")]
    public void InvalidRequiredTypesAndAmbiguousJsonRejected(string old, string replacement, string code)
    {
        var f = new LabelerFixture();
        f.WriteRows(LabelerFixture.Row(1).Replace(old, replacement, StringComparison.Ordinal));
        Assert.Equal(code, Assert.Throws<LabelerException>(() => f.Load()).Code);
    }

    /// <summary>Rejects duplicate record identities and invalid UTF-8 in the input.</summary>
    [Fact]
    public void DuplicateIdentitiesAndInvalidUtf8AreRejected()
    {
        var f = new LabelerFixture();
        f.WriteRows(LabelerFixture.Row(1), LabelerFixture.Row(1));
        Assert.Equal("input-duplicate-identity", Assert.Throws<LabelerException>(() => f.Load()).Code);
        File.WriteAllBytes(f.Input, [0xC3, 0x28]);
        Assert.Equal("input-utf8", Assert.Throws<LabelerException>(() => f.Load()).Code);
    }

    /// <summary>Checks that invalid labels and category combinations leave storage unchanged.</summary>
    [Theory]
    [InlineData("Good", "hallucination")]
    [InlineData("Bad", "")]
    [InlineData("Bad", "Hallucination")]
    [InlineData("Bad", "hallucination,other")]
    [InlineData("Unknown", "")]
    public void InvalidHumanLabelCombinationsNeverWrite(string label, string category)
    {
        var f = new LabelerFixture();
        using var store = new LabelStore(f.Load(), f.Labels);
        Assert.Equal("invalid-label-category", Assert.Throws<LabelerException>(() => SaveWithDiagnostic(store, 0, label, category, 0)).Code);
        Assert.False(File.Exists(f.Labels));
        Assert.Empty(store.Snapshot.Labels);
    }

    /// <summary>Checks each allowed category and removes the category when a record becomes Good.</summary>
    [Fact]
    public void EveryFixedCategoryIsEditableAndGoodClearsIt()
    {
        var f = new LabelerFixture();
        using var store = new LabelStore(f.Load(), f.Labels);
        long revision = 0;
        foreach (var category in LabelStore.Categories)
            Assert.Equal(category, SaveWithDiagnostic(store, 0, "Bad", category, revision++).FailureCategory);
        Assert.Equal("", SaveWithDiagnostic(store, 0, "Good", "", revision).FailureCategory);
    }

    /// <summary>Uses the revision to reject stale writes without mutating snapshots already returned.</summary>
    [Fact]
    public void RevisionConflictAndImmutableSnapshotPreventLostLabels()
    {
        var f = new LabelerFixture();
        using var store = new LabelStore(f.Load(), f.Labels);
        var before = store.Snapshot;
        SaveWithDiagnostic(store, 0, "Good", "", 0);
        var bytes = File.ReadAllBytes(f.Labels);
        var conflict = Assert.Throws<LabelerException>(() => SaveWithDiagnostic(store, 0, "Bad", "other", 0));
        Assert.Equal(409, conflict.Status);
        Assert.Equal("revision-conflict", conflict.Code);
        Assert.Equal(bytes, File.ReadAllBytes(f.Labels));
        Assert.Empty(before.Labels);
        Assert.Equal("Good", store.Snapshot.Labels[0].Label);
    }

    /// <summary>Checks that simultaneous local saves serialize and reject the writer with a stale revision.</summary>
    [Fact]
    public async Task ConcurrentInProcessSavesSerializeAndRejectOneStaleWriter()
    {
        var f = new LabelerFixture();
        using var store = new LabelStore(f.Load(), f.Labels);
        async Task<string> Save(string label, string category) => await Task.Run(() =>
        {
            try { return SaveWithDiagnostic(store, 0, label, category, 0).Label; }
            catch (LabelerException ex) { return ex.Code; }
        });
        var results = await Task.WhenAll(Save("Good", ""), Save("Bad", "other"));
        Assert.Single(results, result => result == "revision-conflict");
        Assert.Equal(1, store.Snapshot.Labels[0].Revision);
    }

    /// <summary>Checks that a failed atomic commit preserves the old CSV and in-memory state and removes only owned scratch.</summary>
    [Fact]
    public void FailedAtomicCommitKeepsOldCsvAndMemoryAndCleansOnlyOwnedTemporaryFile()
    {
        var f = new LabelerFixture();
        var fail = false;
        using var store = new LabelStore(f.Load(), f.Labels, (source, target) =>
        {
            if (fail) throw new IOException("Synthetic failure");
            File.Move(source, target, true);
        });
        SaveWithDiagnostic(store, 0, "Good", "", 0);
        var old = store.Snapshot;
        var bytes = File.ReadAllBytes(f.Labels);
        var unrelated = System.IO.Path.Combine(f.Directory, "not-ours.tmp");
        File.WriteAllText(unrelated, "Retain");
        fail = true;
        Assert.Equal("save-failed", Assert.Throws<LabelerException>(() => SaveWithDiagnostic(store, 0, "Bad", "other", 1)).Code);
        Assert.Same(old, store.Snapshot);
        Assert.Equal(bytes, File.ReadAllBytes(f.Labels));
        Assert.Single(System.IO.Directory.GetFiles(f.Directory, "*.tmp"));
        Assert.Equal("Retain", File.ReadAllText(unrelated));
    }

    /// <summary>Rejects replacing a label CSV that another writer has changed.</summary>
    [Fact]
    public void ExternalCsvModificationIsNeverClobbered()
    {
        var f = new LabelerFixture();
        using var store = new LabelStore(f.Load(), f.Labels);
        SaveWithDiagnostic(store, 0, "Good", "", 0);
        File.AppendAllText(f.Labels, "External edit");
        var bytes = File.ReadAllBytes(f.Labels);
        Assert.Equal("external-change", Assert.Throws<LabelerException>(() => SaveWithDiagnostic(store, 1, "Good", "", 0)).Code);
        Assert.Equal(bytes, File.ReadAllBytes(f.Labels));
        Assert.Single(store.Snapshot.Labels);
    }

    /// <summary>Rejects overwriting a file another writer creates before the store's first save.</summary>
    [Fact]
    public void ExternalFileCreationBeforeFirstSaveIsNeverClobbered()
    {
        var f = new LabelerFixture();
        using var store = new LabelStore(f.Load(), f.Labels);
        File.WriteAllText(f.Labels, "External annotations");
        Assert.Equal("external-change", Assert.Throws<LabelerException>(() => SaveWithDiagnostic(store, 0, "Good", "", 0)).Code);
        Assert.Equal("External annotations", File.ReadAllText(f.Labels));
    }

    /// <summary>Distinguishes an actively held sidecar lock from a leftover sidecar file at restart.</summary>
    [Fact]
    public async Task SidecarBlocksSecondProcessButItsPresenceDoesNotBlockRestart()
    {
        var f = new LabelerFixture();
        using (var store = new LabelStore(f.Load(), f.Labels))
        {
            Assert.Equal("labels-writer-active", Assert.Throws<LabelerException>(() => new LabelStore(f.Load(), f.Labels)).Code);
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var arg in new[] { typeof(LabelerApp).Assembly.Location, "--input", f.Input, "--labels", f.Labels }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(1, process.ExitCode);
            Assert.Contains("labels-writer-active", await error);
        }
        Assert.True(File.Exists(f.Labels + ".lock"));
        using var restarted = new LabelStore(f.Load(), f.Labels);
        Assert.Empty(restarted.Snapshot.Labels);
    }

    /// <summary>Checks that resume validates each part of the CSV contract without rewriting rejected data.</summary>
    [Theory]
    [InlineData("dataset", "csv-dataset")]
    [InlineData("duplicate", "csv-duplicate-identity")]
    [InlineData("schema", "csv-schema")]
    [InlineData("quote", "csv-unclosed-quote")]
    [InlineData("revision", "csv-revision")]
    [InlineData("label", "csv-label-category")]
    [InlineData("category", "csv-label-category")]
    [InlineData("identity", "csv-identity")]
    [InlineData("question", "csv-record")]
    [InlineData("time", "csv-time")]
    public void ResumeValidatesWholeCsvWithoutChangingIt(string mutation, string code)
    {
        var f = new LabelerFixture();
        using (var store = new LabelStore(f.Load(), f.Labels)) SaveWithDiagnostic(store, 0, "Good", "", 0);
        var csv = File.ReadAllText(f.Labels);
        csv = mutation switch
        {
            "dataset" => csv.Replace(f.Load().Sha256, new string('0', 64), StringComparison.Ordinal),
            "duplicate" => csv + csv.Split("\r\n")[1] + "\r\n",
            "schema" => "question,label\r\nunknown,Good\r\n",
            "quote" => csv + "\"unfinished",
            "revision" => csv.Replace("\"Good\",\"\",\"1\"", "\"Good\",\"\",\"0\"", StringComparison.Ordinal),
            "label" => csv.Replace("\"Good\"", "\"Automatic\"", StringComparison.Ordinal),
            "category" => csv.Replace("\"Good\",\"\"", "\"Good\",\"other\"", StringComparison.Ordinal),
            "identity" => csv.Replace("opaque-run:0001", "unknown", StringComparison.Ordinal),
            "question" => csv.Replace("Same question", "Changed", StringComparison.Ordinal),
            "time" => csv.Replace("+00:00", "+01:00", StringComparison.Ordinal),
            _ => throw new InvalidOperationException()
        };
        File.WriteAllText(f.Labels, csv, Dataset.StrictUtf8);
        var ex = Assert.Throws<LabelerException>(() => new LabelStore(f.Load(), f.Labels));
        Assert.Equal(code, ex.Code);
        Assert.True(ex.Line > 0);
        Assert.Equal(csv, File.ReadAllText(f.Labels));
    }

    /// <summary>Checks that matching questions do not imply the same dataset when result bytes differ.</summary>
    [Fact]
    public void SameQuestionFileWithDifferentResultBytesIsDifferentDataset()
    {
        var f = new LabelerFixture();
        using (var store = new LabelStore(f.Load(), f.Labels)) SaveWithDiagnostic(store, 0, "Good", "", 0);
        f.WriteRows(LabelerFixture.Row(1, content: "Changed response"), LabelerFixture.Row(2));
        Assert.Equal("csv-dataset", Assert.Throws<LabelerException>(() => new LabelStore(f.Load(), f.Labels)).Code);
    }

    /// <summary>Rejects an output that collides with the input without changing the input bytes.</summary>
    [Fact]
    public void InputCollisionFailsWithoutChangingInput()
    {
        var f = new LabelerFixture();
        var bytes = File.ReadAllBytes(f.Input);
        Assert.Equal("labels-input-collision", Assert.Throws<LabelerException>(() => new LabelStore(f.Load(), f.Input)).Code);
        Assert.Equal(bytes, File.ReadAllBytes(f.Input));
    }

    /// <summary>Pins the command's defaults and accepted explicit option overrides.</summary>
    [Fact]
    public void CliDefaultsAndOverridesAreExplicit()
    {
        var options = LabelerOptions.Parse(["--input", "example.jsonl"]);
        Assert.Equal(System.IO.Path.GetFullPath("example.labels.csv"), options.Labels);
        Assert.Equal(5198, options.Port);
        Assert.Equal(5200, LabelerOptions.Parse(["--input", "example.jsonl", "--port", "5200"]).Port);
    }

    /// <summary>Rejects invalid ports, arbitrary binding URLs, and repeated input options.</summary>
    [Theory]
    [InlineData("--port", "0")]
    [InlineData("--port", "65536")]
    [InlineData("--port", "bad")]
    [InlineData("--urls", "http://*:5198")]
    [InlineData("--input", "duplicate")]
    public void InvalidCliCannotExpandServerScope(string option, string value)
        => Assert.Throws<LabelerException>(() => LabelerOptions.Parse(["--input", "test.jsonl", option, value]));
}

/// <summary>Creates isolated synthetic datasets and label output paths for store and HTTP tests.</summary>
internal sealed class LabelerFixture
{
    // Unique, synthetic, retained test artifacts; never write beside a real evaluation dataset.
    /// <summary>Gets the unique fixture directory under the test output.</summary>
    public string Directory { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "labeler-tests", Guid.NewGuid().ToString("N"));

    /// <summary>Gets the fixture's input JSONL path.</summary>
    public string Input => System.IO.Path.Combine(Directory, "input.jsonl");

    /// <summary>Gets the fixture's label CSV path.</summary>
    public string Labels => System.IO.Path.Combine(Directory, "labels.csv");

    /// <summary>Creates a fixture directory and writes its initial rows.</summary>
    public LabelerFixture()
    {
        System.IO.Directory.CreateDirectory(Directory);
        WriteRows(Row(1), Row(2));
    }
    /// <summary>Serializes one synthetic search result with configurable identity, question, and response.</summary>
    public static string Row(int ordinal, string question = "Same question", string? content = "Full answer", string? run = null, string? scenario = null)
        => JsonSerializer.Serialize(new
        {
            runId = run ?? "opaque-run", scenarioId = scenario ?? $"opaque-run:{ordinal:D4}",
            scenario = new { ordinal, question }, outcome = content is null ? "Failed" : "Returned",
            response = content is null ? null : new { content, status = "Partial" },
            messages = new[] { new { role = "assistant", text = "Saved trace <script>" } },
            error = content is null ? new { code = "LegacyFailure" } : null
        });
    /// <summary>Writes the supplied JSONL rows using the dataset's strict UTF-8 encoding.</summary>
    public void WriteRows(params string[] rows) => File.WriteAllText(Input, string.Join("\n", rows) + "\n", Dataset.StrictUtf8);

    /// <summary>Loads the synthetic input through the production dataset reader.</summary>
    public Dataset Load() => Dataset.Load(Input);
}
