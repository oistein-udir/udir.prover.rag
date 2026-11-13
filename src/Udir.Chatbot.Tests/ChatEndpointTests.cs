using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Udir.Chatbot.Api;
using Udir.Chatbot.Core;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class ChatEndpointTests
{
    [Fact]
    public async Task HandleAsync_WriteFailsMidStream_PropagatesWithoutWritingAgain()
    {
        var body = new FailingWriteStream(() => throw new IOException("Broken pipe"));
        var context = new DefaultHttpContext { Response = { Body = body } };
        var chat = new StubChatService { Stream = _ => StubChatService.TokensThenThrow(new InvalidOperationException("Must not be reported."), "Hei", " der") };

        await Assert.ThrowsAsync<IOException>(() => HandleAsync(chat, context));

        Assert.Equal(1, body.WriteCount);
    }

    [Fact]
    public async Task HandleAsync_ClientDisconnectsDuringWrite_ReturnsWithoutWritingAgain()
    {
        using var aborted = new CancellationTokenSource();
        var body = new FailingWriteStream(() =>
        {
            aborted.Cancel();
            throw new OperationCanceledException(aborted.Token);
        });
        var context = new DefaultHttpContext { Response = { Body = body }, RequestAborted = aborted.Token };
        var chat = new StubChatService { Stream = _ => StubChatService.Tokens("Hei", " der") };

        await HandleAsync(chat, context);

        Assert.Equal(1, body.WriteCount);
    }

    private static Task<IResult> HandleAsync(IChatService chat, HttpContext context) =>
        ChatEndpoint.HandleAsync(
            new ChatRequest("hei"),
            chat,
            TestEndpoints.Endpoints,
            new ErrorDiagnosticsOptions(IncludeDiagnostics: true),
            NullLoggerFactory.Instance,
            context);

    /// <summary>A response body that counts writes and fails each one with <c>fail</c>.</summary>
    private sealed class FailingWriteStream(Action fail) : Stream
    {
        public int WriteCount { get; private set; }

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
            WriteCount++;
            fail();
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteCount++;
            fail();

            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
