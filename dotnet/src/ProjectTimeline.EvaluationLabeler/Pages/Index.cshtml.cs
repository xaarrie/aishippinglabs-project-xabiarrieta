using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ProjectTimeline.EvaluationLabeler.Pages;

/// <summary>Loads the selected record and handles label saves and CSV downloads for the index page.</summary>
/// <param name="store">Single-writer store for the configured dataset.</param>
public sealed class IndexModel(LabelStore store) : PageModel
{
    /// <summary>Gets the dataset used to populate navigation and record metadata.</summary>
    public Dataset Dataset => store.Dataset;

    /// <summary>Gets the label snapshot captured for the current page render.</summary>
    public LabelSnapshot State { get; private set; } = null!;

    /// <summary>Gets the evaluation record selected for the page.</summary>
    public EvaluationRecord Record { get; private set; } = null!;

    /// <summary>Gets the selected record's saved label, if any.</summary>
    public Annotation? Annotation { get; private set; }

    /// <summary>Renders the requested record or resumes at the snapshot's next selection.</summary>
    public IActionResult OnGet()
    {
        if (Request.Query.Keys.Any(key => key != "record"))
            return BadRequest();

        // Use one snapshot for navigation, progress, and the current annotation.
        State = store.Snapshot;
        var selection = State.Resume(Dataset);
        if (Request.Query.TryGetValue("record", out var value)
            && (value.Count != 1 || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out selection)
                || selection < 0 || selection >= Dataset.Records.Length))
            return BadRequest();

        Record = Dataset.Records[selection];
        Annotation = State.Labels.GetValueOrDefault(selection);
        return Page();
    }

    /// <summary>Downloads the saved CSV, or returns a storage error if the store cannot serve it.</summary>
    public IActionResult OnGetDownload()
    {
        if (Request.Query.Count != 1 || Request.Query["handler"] != "Download")
            return BadRequest();

        try
        {
            return File(store.DownloadCsv(), "text/csv; charset=utf-8", "evaluation-labels.csv");
        }
        catch (LabelerException ex)
        {
            return new JsonResult(new { code = ex.Code,
                message = "No CSV downloaded. Save a label first; if storage changed, restart to validate before retrying." })
                { StatusCode = ex.Status };
        }
    }

    /// <summary>Validates a label form, saves against its expected revision, and returns updated progress.</summary>
    public async Task<IActionResult> OnPostLabelAsync()
    {
        if (!Request.HasFormContentType || Request.Query.Count != 1 || Request.Query["handler"] != "Label")
            return BadRequest();

        // Reject surplus keys or repeated values so each submitted field has one interpretation.
        var form = await Request.ReadFormAsync();
        string[] allowed = ["record", "label", "category", "expectedRevision", "__RequestVerificationToken"];
        if (form.Count != allowed.Length || form.Keys.Any(key => !allowed.Contains(key))
            || form.Any(field => field.Value.Count != 1)
            || !int.TryParse(form["record"], NumberStyles.None, CultureInfo.InvariantCulture, out var record)
            || !long.TryParse(form["expectedRevision"], NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
            return BadRequest();
        try
        {
            // The store rejects a stale revision rather than overwriting another tab's edit.
            var saved = store.Save(record, form["label"].ToString(), form["category"].ToString(), revision);
            var state = store.Snapshot;
            return new JsonResult(new { record, saved.Label, saved.FailureCategory, saved.Revision,
                labeled = state.Labeled, total = Dataset.Records.Length, pending = state.Pending });
        }
        catch (LabelerException ex)
        {
            var message = ex.Status == 409
                ? "Labels changed in another tab or on disk. Reload before editing; this click was not saved."
                : "This click was not saved. Check storage or selection, then reload or retry.";
            return new JsonResult(new { code = ex.Code, message }) { StatusCode = ex.Status };
        }
    }
}
