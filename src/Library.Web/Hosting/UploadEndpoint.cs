using Library.Core.Abstractions;
using Library.Core.Model;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Library.Web.Hosting;

/// <param name="Job">Null when no file of the batch was accepted.</param>
internal sealed record UploadResult(long? Job, IReadOnlyList<UploadedFile> Files);

internal static class UploadEndpoint
{
    public const string Path = "/api/upload";

    /// <summary>The default name of the antiforgery header; app.js sends it.</summary>
    public const string TokenHeader = "RequestVerificationToken";

    // Kestrel's own limit of 30 MB is for the whole request; the store limits each file instead.
    public static void MapUpload(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost(Path, UploadAsync).WithMetadata(new DisableRequestSizeLimitAttribute());

    private static async Task<Results<Ok<UploadResult>, ProblemHttpResult>> UploadAsync(HttpContext context, IAntiforgery antiforgery, UploadStore store, IIngestJobs jobs)
    {
        // Without the header, or with an empty one, the antiforgery service would read the whole body as a form,
        // which is what streaming avoids.
        if (StringValues.IsNullOrEmpty(context.Request.Headers[TokenHeader]) || !await antiforgery.IsRequestValidAsync(context))
        {
            return TypedResults.Problem("This page is out of date. Reload it and try again.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var type) || HeaderUtilities.RemoveQuotes(type.Boundary).Value is not { Length: > 0 } boundary)
        {
            return TypedResults.Problem("Expected multipart/form-data.", statusCode: StatusCodes.Status415UnsupportedMediaType);
        }

        using var batch = store.Open();
        var reader = new MultipartReader(boundary, context.Request.Body);
        while (await reader.ReadNextSectionAsync(context.RequestAborted) is { } section)
        {
            if (section.GetContentDispositionHeader() is { } disposition && disposition.IsFileDisposition())
            {
                var name = disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName;
                await batch.ReceiveAsync(HeaderUtilities.RemoveQuotes(name).Value, section.Body, context.RequestAborted);
            }
        }

        // Everything is here: from now on the batch is finished even if the browser has left.
        var files = batch.Complete();
        var stored = files.Where(f => f.StoredAs is not null).Select(f => f.StoredAs!).ToList();
        if (stored.Count == 0)
        {
            return TypedResults.Ok(new UploadResult(null, files));
        }

        try
        {
            return TypedResults.Ok(new UploadResult(await jobs.EnqueueAsync(IngestJobKind.Add, new IngestJobPayload { Files = stored }, CancellationToken.None), files));
        }
        catch
        {
            batch.Withdraw(stored);
            throw;
        }
    }
}
