using System.Text;
using System.Threading.Channels;
using Backend.Features.Localization.Core;
using Microsoft.AspNetCore.Http;

namespace Backend.Tests.Features.Localization.Core;

/// <summary>
/// Tests for <see cref="LocalizationChangeStream"/>, the server-sent-events writer behind
/// <c>GET /localization/resources/changes</c>, run over a <see cref="DefaultHttpContext"/> whose body
/// records each flushed event and a fake change source the test drives - no host, database or files.
/// </summary>
public class LocalizationChangeStreamTests
{
    private static readonly TimeSpan NoHeartbeat = TimeSpan.FromHours(1);

    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Sends_The_Current_Version_On_Connect_With_Event_Stream_Headers()
    {
        var changes = new FakeChanges("v1");
        await using var run = StreamRun.Start(changes, NoHeartbeat);

        (await run.NextEventAsync()).Should().Be("event: version\ndata: {\"version\":\"v1\"}\n\n");
        run.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        run.Response.ContentType.Should().Be("text/event-stream");
        run.Response.Headers.CacheControl.ToString().Should().Be("no-cache, no-transform");
        run.Response.Headers["X-Accel-Buffering"].ToString().Should().Be("no");
    }

    [Fact]
    public async Task Sends_The_New_Version_On_Each_Change()
    {
        var changes = new FakeChanges("v1");
        await using var run = StreamRun.Start(changes, NoHeartbeat);
        await run.NextEventAsync();

        changes.Change("v2");
        (await run.NextEventAsync()).Should().Be("event: version\ndata: {\"version\":\"v2\"}\n\n");

        changes.Change("v3");
        (await run.NextEventAsync()).Should().Be("event: version\ndata: {\"version\":\"v3\"}\n\n");
    }

    [Fact]
    public async Task Repeats_The_Current_Version_As_A_Heartbeat_When_Idle()
    {
        var changes = new FakeChanges("v1");
        await using var run = StreamRun.Start(changes, TimeSpan.FromMilliseconds(50));
        await run.NextEventAsync();

        (await run.NextEventAsync()).Should().Be("event: version\ndata: {\"version\":\"v1\"}\n\n");
        (await run.NextEventAsync()).Should().Be("event: version\ndata: {\"version\":\"v1\"}\n\n");

        changes.Change("v2");
        var events = new List<string>();
        while (!events.Contains("event: version\ndata: {\"version\":\"v2\"}\n\n"))
        {
            events.Add(await run.NextEventAsync());
        }
    }

    [Fact]
    public async Task Ends_Cleanly_When_The_Request_Is_Aborted()
    {
        var changes = new FakeChanges("v1");
        await using var run = StreamRun.Start(changes, NoHeartbeat);
        await run.NextEventAsync();

        await run.RequestAborted.CancelAsync();

        await run.Completion.WaitAsync(StepTimeout, TestContext.Current.CancellationToken);
        run.Completion.IsCompletedSuccessfully.Should().BeTrue("an aborted request is the normal end of an event stream");
    }

    [Fact]
    public async Task Ends_Cleanly_When_The_Application_Stops()
    {
        var changes = new FakeChanges("v1");
        await using var run = StreamRun.Start(changes, NoHeartbeat);
        await run.NextEventAsync();

        await run.ApplicationStopping.CancelAsync();

        await run.Completion.WaitAsync(StepTimeout, TestContext.Current.CancellationToken);
        run.Completion.IsCompletedSuccessfully.Should().BeTrue("a stopping host ends every open stream without an error");
    }

    [Fact]
    public async Task Ends_Cleanly_When_The_Store_Stops_Answering()
    {
        var changes = new FakeChanges("v1");
        await using var run = StreamRun.Start(changes, NoHeartbeat);
        await run.NextEventAsync();

        changes.Dispose();

        await run.Completion.WaitAsync(StepTimeout, TestContext.Current.CancellationToken);
        run.Completion.IsCompletedSuccessfully.Should().BeTrue("a disposed store cancels its waits, which ends the stream");
    }

    /// <summary>One stream being written, with the tokens that end it and the events it has flushed.</summary>
    private sealed class StreamRun : IAsyncDisposable
    {
        private readonly RecordingStream _body;

        private StreamRun(DefaultHttpContext context, RecordingStream body, Task completion,
                          CancellationTokenSource requestAborted, CancellationTokenSource applicationStopping)
        {
            Response = context.Response;
            _body = body;
            Completion = completion;
            RequestAborted = requestAborted;
            ApplicationStopping = applicationStopping;
        }

        public HttpResponse Response { get; }

        public Task Completion { get; }

        public CancellationTokenSource RequestAborted { get; }

        public CancellationTokenSource ApplicationStopping { get; }

        public static StreamRun Start(ILocalizationResourceChanges changes, TimeSpan heartbeat)
        {
            var body = new RecordingStream();
            var context = new DefaultHttpContext();
            context.Response.Body = body;
            var requestAborted = new CancellationTokenSource();
            var applicationStopping = new CancellationTokenSource();

            var completion = Task.Run(() => new LocalizationChangeStream(changes, heartbeat)
                                          .WriteAsync(context.Response, requestAborted.Token, applicationStopping.Token));

            return new StreamRun(context, body, completion, requestAborted, applicationStopping);
        }

        public async Task<string> NextEventAsync()
            => await _body.Flushed.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(StepTimeout);

        public async ValueTask DisposeAsync()
        {
            await RequestAborted.CancelAsync();
            await Completion.WaitAsync(StepTimeout);
            RequestAborted.Dispose();
            ApplicationStopping.Dispose();
        }
    }

    /// <summary>A write-only body that hands each flushed chunk - one event, since every event is flushed - to a channel.</summary>
    private sealed class RecordingStream : Stream
    {
        private readonly MemoryStream _pending = new();

        public Channel<string> Flushed { get; } = Channel.CreateUnbounded<string>();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (_pending)
            {
                _pending.Write(buffer, offset, count);
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            lock (_pending)
            {
                _pending.Write(buffer.Span);
            }

            return ValueTask.CompletedTask;
        }

        public override void Flush()
        {
            lock (_pending)
            {
                if (_pending.Length == 0)
                {
                    return;
                }

                Flushed.Writer.TryWrite(Encoding.UTF8.GetString(_pending.GetBuffer(), 0, (int)_pending.Length));
                _pending.SetLength(0);
            }
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            Flush();
            return Task.CompletedTask;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _pending.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>A change source whose version the test sets, signalling waiters the way the disk store does.</summary>
    private sealed class FakeChanges(string version) : ILocalizationResourceChanges, IDisposable
    {
        private readonly Lock _gate = new();
        private TaskCompletionSource<string> _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Version { get; private set; } = version;

        public Task<string> WaitForChangeAsync(string knownVersion, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                return knownVersion != Version ? Task.FromResult(Version) : _changed.Task.WaitAsync(cancellationToken);
            }
        }

        public void Change(string newVersion)
        {
            lock (_gate)
            {
                Version = newVersion;
                var changed = _changed;
                _changed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                changed.TrySetResult(newVersion);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _changed.TrySetCanceled();
            }
        }
    }
}
