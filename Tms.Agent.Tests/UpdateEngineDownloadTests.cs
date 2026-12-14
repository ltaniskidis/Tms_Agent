using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tms.Agent.Core.Services;
using Tms.Shared.Models;
using Xunit;

namespace Tms.Agent.Tests
{
    public class UpdateEngineDownloadTests
    {
        private sealed class SimulatedDropStream : Stream
        {
            private readonly byte[] _data;
            private readonly int _dropAfterBytes;
            private int _pos;

            public SimulatedDropStream(byte[] data, int dropAfterBytes)
            {
                _data = data;
                _dropAfterBytes = dropAfterBytes;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _data.Length;
            public override long Position { get => _pos; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                if (_pos >= _dropAfterBytes)
                {
                    throw new IOException("Unable to read data from the transport connection: simulated reset.");
                }

                int remainingBeforeDrop = _dropAfterBytes - _pos;
                int toCopy = Math.Min(count, Math.Min(remainingBeforeDrop, _data.Length - _pos));
                if (toCopy <= 0)
                {
                    return Task.FromResult(0);
                }

                Array.Copy(_data, _pos, buffer, offset, toCopy);
                _pos += toCopy;
                return Task.FromResult(toCopy);
            }
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _handler;
            public int CallCount { get; private set; }
            public List<RangeHeaderValue?> ObservedRanges { get; } = new();

            public StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> handler)
            {
                _handler = handler;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                CallCount++;
                ObservedRanges.Add(request.Headers.Range);
                return Task.FromResult(_handler(request, CallCount));
            }
        }

        [Fact]
        public async Task DownloadFileWithResumeAsync_ResumesFromExactOffsetAfterMidStreamReset()
        {
            var payload = Encoding.UTF8.GetBytes(new string('A', 6000) + new string('B', 6000));
            int dropAt = 5000;

            var handler = new StubHandler((req, attempt) =>
            {
                if (attempt == 1)
                {
                    var content = new StreamContent(new SimulatedDropStream(payload, dropAt));
                    content.Headers.ContentLength = payload.Length;
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
                }

                long from = req.Headers.Range?.Ranges.FirstOrDefault()?.From ?? 0;

                var slice = payload[(int)from..];
                var partialContent = new ByteArrayContent(slice);
                partialContent.Headers.ContentLength = slice.Length;
                partialContent.Headers.ContentRange = new ContentRangeHeaderValue(from, payload.Length - 1, payload.Length);
                return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = partialContent };
            });

            var engine = new UpdateEngine(new HttpClient(handler));
            var tempFile = Path.Combine(Path.GetTempPath(), $"tms_dl_test_{Guid.NewGuid():N}.zip");
            try
            {
                await engine.DownloadFileWithResumeAsync("https://example.test/app.zip", tempFile);

                Assert.Equal(2, handler.CallCount);
                Assert.Null(handler.ObservedRanges[0]);
                Assert.NotNull(handler.ObservedRanges[1]);
                Assert.Equal(payload, await File.ReadAllBytesAsync(tempFile));
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public async Task EnsureScriptsLoadedAsync_RetriesOnTransientDropAndPopulatesScriptContent()
        {
            const string sqlText = "---NEW SCRIPT 2366\nSELECT 1;\n---END SCRIPT 2366\n";
            var handler = new StubHandler((req, attempt) =>
            {
                if (attempt == 1)
                {
                    throw new HttpRequestException("Simulated transient connection reset", new IOException("reset"));
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sqlText, Encoding.UTF8, "text/plain")
                };
            });

            var engine = new UpdateEngine(new HttpClient(handler));
            var scripts = new List<ScriptDto>
            {
                new ScriptDto
                {
                    Id = 11,
                    ScriptName = "UPDATE.sql",
                    ScriptFileUrl = "/packages/scripts/script_11_UPDATE.sql",
                    ScriptContent = string.Empty
                }
            };

            await engine.EnsureScriptsLoadedAsync("https://example.test", scripts);

            Assert.Equal(2, handler.CallCount);
            Assert.Equal(sqlText, scripts[0].ScriptContent);
        }

        [Fact]
        public async Task DownloadFileWithResumeAsync_DoesNotRetryOn404NotFound()
        {
            var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound));
            var engine = new UpdateEngine(new HttpClient(handler));
            var tempFile = Path.Combine(Path.GetTempPath(), $"tms_dl_404_{Guid.NewGuid():N}.zip");

            try
            {
                await Assert.ThrowsAsync<HttpRequestException>(() =>
                    engine.DownloadFileWithResumeAsync("https://example.test/missing.zip", tempFile));
                Assert.Equal(1, handler.CallCount);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }
    }
}
