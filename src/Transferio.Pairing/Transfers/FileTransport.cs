using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace Transferio.Pairing.Transfers;

internal static class FileTransport
{
    public static async Task HandleAsync(HttpContext ctx, string origin, FileTransferStore files, bool ready, Action committedChunk)
    {
        var request = ctx.Request;
        var response = ctx.Response;
        if (!ready) { response.StatusCode = 401; return; }
        var parts = (request.Path.Value ?? "").Split('/');
        var isList = parts.Length == 3;
        Guid id = Guid.Empty;
        if (!isList && (parts.Length != 5 || !Guid.TryParseExact(parts[3], "D", out id) || id == Guid.Empty))
        {
            response.StatusCode = 404;
            return;
        }
        var action = isList ? "" : parts[4];
        if (HttpMethods.IsGet(request.Method) && isList)
        {
            await response.WriteAsJsonAsync(files.GetSnapshot(), ctx.RequestAborted);
            return;
        }
        if ((HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) && action == "download")
        {
            if (files.Download(id) is not { } file) { response.StatusCode = 404; return; }
            var original = ctx.RequestAborted;
            using var until = CancellationTokenSource.CreateLinkedTokenSource(original, file.Stop);
            await using var stream = file.Stream;
            ctx.RequestAborted = until.Token;
            try
            {
                await Results.File(stream, "application/octet-stream", file.Name, enableRangeProcessing: true,
                    entityTag: new EntityTagHeaderValue("\"" + id.ToString("N") + "\"")).ExecuteAsync(ctx);
            }
            catch (OperationCanceledException) when (until.IsCancellationRequested) { }
            finally { ctx.RequestAborted = original; }
            return;
        }
        if (!HttpMethods.IsPost(request.Method)) { response.StatusCode = 404; return; }
        if (request.Headers.Origin.Count != 1 || request.Headers.Origin[0] != origin ||
            request.Headers["X-Transferio"].ToString() != "1")
        {
            response.StatusCode = 403;
            return;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        if (action == "chunk")
        {
            if (!string.Equals(request.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase) ||
                request.ContentLength is not long length || length is < 1 or > FileTransferStore.MaxChunkSize ||
                request.Query["offset"].Count != 1 || !long.TryParse(request.Query["offset"][0], NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
            {
                response.StatusCode = 400;
                return;
            }
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bounded)
                bounded.MaxRequestBodySize = FileTransferStore.MaxChunkSize;
            var written = await files.UploadAsync(id, offset, (int)length, request.Body, deadline.Token);
            if (written) committedChunk();
            var status = files.Find(id);
            response.StatusCode = written ? 200 : 409;
            if (status is not null) await response.WriteAsJsonAsync(status, ctx.RequestAborted);
            return;
        }
        if (!request.HasJsonContentType()) { response.StatusCode = 403; return; }
        if (isList)
        {
            FileOffer? offer;
            try { offer = await request.ReadFromJsonAsync<FileOffer>(deadline.Token); }
            catch (JsonException) { offer = null; }
            catch (OperationCanceledException) { offer = null; }
            FileTransferSnapshot? snapshot = offer is null ? null : await files.OfferFromPhoneAsync(offer.Id, offer.Name, offer.Size, deadline.Token, offer.SourceFingerprint);
            if (snapshot is null) response.StatusCode = 409;
            else await response.WriteAsJsonAsync(snapshot, ctx.RequestAborted);
            return;
        }
        bool accepted = action switch
        {
            "accept" => files.AcceptOnPhone(id),
            "decline" => files.DeclineOnPhone(id),
            "received" => files.MarkReceived(id),
            "cancel" => files.Cancel(id),
            "finish" => await files.FinishUploadAsync(id, deadline.Token),
            _ => false
        };
        response.StatusCode = accepted ? 204 : 409;
    }

    private sealed record FileOffer(Guid Id, string? Name, long Size, string? SourceFingerprint);
}