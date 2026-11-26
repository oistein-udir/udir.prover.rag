using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Udir.Chatbot.Ingestion.Services;

namespace Udir.Chatbot.Ingestion.Pages;

public sealed class IndexModel(IngestionJobService jobs, IOptions<IngestionSettings> options) : PageModel
{
    [BindProperty]
    public string? Urls { get; set; }

    [BindProperty]
    public bool TopLevelOnly { get; set; }

    [BindProperty]
    public int MaxPages { get; set; }

    [BindProperty]
    public List<IFormFile> Uploads { get; set; } = [];

    [TempData]
    public string? Message { get; set; }

    public long MaxUploadMegabytes => options.Value.MaxUploadMegabytes;

    public void OnGet()
    {
        TopLevelOnly = !options.Value.FollowLinks;
        MaxPages = options.Value.MaxPages;
    }

    public async Task<IActionResult> OnPostUrlsAsync()
    {
        var urls = (Urls ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (MaxPages <= 0)
        {
            ModelState.AddModelError(nameof(MaxPages), "Maximum pages must be a positive integer.");
        }

        if (urls.Length == 0)
        {
            ModelState.AddModelError(nameof(Urls), "Enter at least one URL.");
        }
        else
        {
            foreach (var error in IngestionJobService.ValidateUrls(urls))
            {
                ModelState.AddModelError(nameof(Urls), error);
            }
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var created = await jobs.QueueUrlJobsAsync(urls, TopLevelOnly, MaxPages);

        Message = $"Queued {created.Count} URL job(s).";

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUploadAsync(CancellationToken cancellationToken)
    {
        var files = Uploads.ToList();

        if (files.Count == 0)
        {
            ModelState.AddModelError(nameof(Uploads), "Choose at least one file.");
        }

        foreach (var file in files)
        {
            if (!IngestionJobService.IsSupportedFile(file.FileName))
            {
                ModelState.AddModelError(nameof(Uploads), $"'{file.FileName}' is not supported. Allowed: .pdf, .eml, .txt, .md.");
            }
            else if (file.Length == 0)
            {
                ModelState.AddModelError(nameof(Uploads), $"'{file.FileName}' is empty.");
            }
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        foreach (var file in files)
        {
            await jobs.QueueFileAsync(file, cancellationToken);
        }

        Message = $"Queued {files.Count} file job(s).";

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRerunAsync(int id)
    {
        var job = await jobs.RerunAsync(id);

        Message = job is null
            ? $"Job {id} cannot be re-run right now."
            : $"Re-queued job {id} as job {job.Id}.";

        return RedirectToPage();
    }
}
