using System.Text.Json;

namespace Backend.Features.Localization.Core;

/// <summary>
/// Writes the server-sent-events stream that tells a development web app the shipped locale files
/// changed: one <c>version</c> event on connect, another each time the content changes, and the same
/// event again as a heartbeat whenever nothing has happened for the heartbeat interval, so a proxy does
/// not close an idle connection and the client can tell a live stream from a dead one. Every event is
/// <c>event: version</c> with <c>data: {"version":"&lt;hex&gt;"}</c> and is flushed as it is written.
/// </summary>
/// <remarks>
/// The stream carries the content version alone - the same for every caller - so it needs no session,
/// tenant or culture. It ends quietly when the request is aborted, when the application starts stopping,
/// and when the store stops answering (disposed): a client that has gone, or a host shutting down, is
/// the normal end of an event stream, not a failure to report.
/// </remarks>
sealed class LocalizationChangeStream(ILocalizationResourceChanges changes, TimeSpan? heartbeatInterval = null)
{
    /// <summary>The idle interval after which the current version is sent again.</summary>
    public static readonly TimeSpan DefaultHeartbeatInterval = TimeSpan.FromSeconds(20);

    public const string ContentType = "text/event-stream";

    public const string EventName = "version";

    private readonly TimeSpan _heartbeatInterval = heartbeatInterval ?? DefaultHeartbeatInterval;

    /// <summary>
    /// Sets the event-stream headers on <paramref name="response"/> and writes events until
    /// <paramref name="requestAborted"/> or <paramref name="applicationStopping"/> is cancelled, or the
    /// store stops answering. Returns normally in every one of those cases.
    /// </summary>
    public async Task WriteAsync(HttpResponse response, CancellationToken requestAborted, CancellationToken applicationStopping)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, applicationStopping);
        var cancellationToken = stop.Token;

        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = ContentType;
        // no-transform: a compressing proxy in between (Next's own compression, when `/api` is reached through
        // a rewrite) would otherwise gzip the stream and hold the events in its buffer.
        response.Headers.CacheControl = "no-cache, no-transform";
        // nginx (and proxies honouring the same header) would otherwise hold the events in its buffer.
        response.Headers["X-Accel-Buffering"] = "no";

        try
        {
            var version = changes.Version;
            await WriteEventAsync(response, version, cancellationToken);

            Task<string>? changed = null;
            while (true)
            {
                changed ??= changes.WaitForChangeAsync(version, cancellationToken);

                using (var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    var due = Task.Delay(_heartbeatInterval, heartbeat.Token);
                    var first = await Task.WhenAny(changed, due);
                    heartbeat.Cancel();

                    if (first == changed)
                    {
                        version = await changed;
                        changed = null;
                    }
                    else
                    {
                        // Observes a cancelled delay as the end of the stream; a delay that ran out is the heartbeat.
                        await due;
                    }
                }

                await WriteEventAsync(response, version, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // The client went, the host is stopping, or the store was disposed.
        }
        catch (IOException)
        {
            // A write raced the connection closing (a reset connection surfaces as an IOException).
        }
    }

    private static async Task WriteEventAsync(HttpResponse response, string version, CancellationToken cancellationToken)
    {
        var data = JsonSerializer.Serialize(new VersionEvent(version), JsonSerializerOptions.Web);
        await response.WriteAsync($"event: {EventName}\ndata: {data}\n\n", cancellationToken);
        await response.Body.FlushAsync(cancellationToken);
    }

    /// <summary>The <c>data</c> of a <c>version</c> event.</summary>
    private sealed record VersionEvent(string Version);
}
