using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.WebhooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Services;
using VirtoCommerce.WebHooksModule.Data.Services;
using Xunit;

namespace VirtoCommerce.WebhooksModule.Tests
{
    public class RetriableWebHookSenderResponseTests
    {
        private const int ExpectedResponseLimit = 64 * 1024;
        private const int HugeResponseLength = 4 * 1024 * 1024;

        private readonly Mock<IWebHookLogger> _webHookLoggerMock = new();
        private WebhookFeedEntry _loggedFeedEntry;

        public RetriableWebHookSenderResponseTests()
        {
            _webHookLoggerMock
                .Setup(x => x.LogAsync(It.IsAny<WebhookFeedEntry>()))
                .Callback<WebhookFeedEntry>(x => _loggedFeedEntry = x)
                .ReturnsAsync((WebhookFeedEntry x) => x);
        }

        [Fact]
        public async Task SendWebHookAsync_HugeSuccessfulResponse_ReadsAndStoresABoundedPart()
        {
            var content = new CountingStream(HugeResponseLength);
            using var sender = CreateSender(HttpStatusCode.OK, content);

            var response = await sender.SendWebHookAsync(CreateWorkItem());

            Assert.True(response.IsSuccessfull);
            Assert.InRange(content.BytesRead, 1, ExpectedResponseLimit);
            Assert.InRange(response.ResponseParams.Body.Length, 1, ExpectedResponseLimit);
            Assert.InRange(_loggedFeedEntry.ResponseBody.Length, 1, ExpectedResponseLimit);
        }

        [Fact]
        public async Task SendWebHookAsync_HugeErrorResponse_ReadsAndStoresABoundedPart()
        {
            var content = new CountingStream(HugeResponseLength);
            using var sender = CreateSender(HttpStatusCode.InternalServerError, content);

            await Assert.ThrowsAsync<WebHookSendException>(() => sender.SendWebHookAsync(CreateWorkItem()));

            Assert.InRange(content.BytesRead, 1, ExpectedResponseLimit);
            Assert.InRange(_loggedFeedEntry.ResponseBody.Length, 1, ExpectedResponseLimit);
            Assert.Equal((int)HttpStatusCode.InternalServerError, _loggedFeedEntry.Status);
        }

        [Fact]
        public async Task SendWebHookAsync_SmallResponse_IsKeptWhole()
        {
            const string body = "{\"received\":true,\"text\":\"Grüße\"}";
            using var sender = CreateSender(HttpStatusCode.OK, new StringContent(body));

            var response = await sender.SendWebHookAsync(CreateWorkItem());

            Assert.True(response.IsSuccessfull);
            Assert.Equal(body, response.ResponseParams.Body);
            Assert.Equal(body, _loggedFeedEntry.ResponseBody);
        }

        [Fact]
        public async Task SendWebHookAsync_ResponseLimitSetting_ReadsAndStoresAtMostThatMuch()
        {
            const int limit = 1024;
            var content = new CountingStream(HugeResponseLength);
            using var sender = CreateSender(HttpStatusCode.OK, new StreamContent(content), limit);

            var response = await sender.SendWebHookAsync(CreateWorkItem());

            Assert.True(response.IsSuccessfull);
            Assert.InRange(content.BytesRead, 1, limit);
            Assert.InRange(response.ResponseParams.Body.Length, 1, limit);
            Assert.InRange(_loggedFeedEntry.ResponseBody.Length, 1, limit);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(int.MinValue)]
        public async Task SendWebHookAsync_ResponseLimitSettingZeroOrLess_UsesTheDefaultLimit(int limit)
        {
            var content = new CountingStream(HugeResponseLength);
            using var sender = CreateSender(HttpStatusCode.OK, new StreamContent(content), limit);

            var response = await sender.SendWebHookAsync(CreateWorkItem());

            Assert.True(response.IsSuccessfull);
            Assert.Equal(ExpectedResponseLimit, content.BytesRead);
            Assert.Equal(ExpectedResponseLimit, response.ResponseParams.Body.Length);
            Assert.Equal(ExpectedResponseLimit, _loggedFeedEntry.ResponseBody.Length);
        }

        [Fact]
        public async Task SendWebHookAsync_ResponseLimitSettingAboveTheMaximum_IsLoweredToTheMaximum()
        {
            const int maximum = 10 * 1024 * 1024;
            var content = new CountingStream(maximum + 1024 * 1024);
            using var sender = CreateSender(HttpStatusCode.OK, new StreamContent(content), int.MaxValue);

            var response = await sender.SendWebHookAsync(CreateWorkItem());

            Assert.True(response.IsSuccessfull);
            Assert.Equal(maximum, content.BytesRead);
            Assert.Equal(maximum, response.ResponseParams.Body.Length);
        }

        private RetriableWebHookSender CreateSender(HttpStatusCode statusCode, Stream content)
        {
            return CreateSender(statusCode, new StreamContent(content));
        }

        private RetriableWebHookSender CreateSender(HttpStatusCode statusCode, HttpContent content, int responseLimit = 0)
        {
            var httpClientFactoryMock = new Mock<IHttpClientFactory>();
            httpClientFactoryMock
                .Setup(x => x.CreateClient(It.IsAny<string>()))
                .Returns(() => new HttpClient(new StubHandler(statusCode, content)));

            // No retries: a failed send is reported at once
            var settingsManagerMock = new Mock<ISettingsManager>();
            settingsManagerMock
                .Setup(x => x.GetObjectSettingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new ObjectSettingEntry { Value = 0 });
            // The response limit: 0 or less falls back to the 64 KB default
            settingsManagerMock
                .Setup(x => x.GetObjectSettingAsync("Webhooks.General.MaxResponseContentLength", It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new ObjectSettingEntry { Value = responseLimit });

            return new RetriableWebHookSender(_webHookLoggerMock.Object, Mock.Of<IWebHookFeedService>(), settingsManagerMock.Object, httpClientFactoryMock.Object);
        }

        private static WebhookWorkItem CreateWorkItem()
        {
            return new WebhookWorkItem
            {
                EventId = "VirtoCommerce.Fake.Events.OrderChangedEvent",
                WebHook = new Webhook
                {
                    Id = "webhook1",
                    Url = "https://receiver.example.com/hook",
                    RequestParams = new WebhookHttpParams { Body = "[]" },
                },
            };
        }

        private sealed class StubHandler(HttpStatusCode statusCode, HttpContent content) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(new HttpResponseMessage(statusCode) { Content = content, RequestMessage = request });
            }
        }

        /// <summary>
        /// A readable stream of the given length that counts how many bytes were read from it.
        /// </summary>
        private sealed class CountingStream(long length) : Stream
        {
            private long _position;

            public long BytesRead => _position;

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override int Read(byte[] buffer, int offset, int count)
            {
                var toRead = (int)Math.Min(count, length - _position);
                Array.Fill(buffer, (byte)'a', offset, toRead);
                _position += toRead;

                return toRead;
            }

            public override void Flush()
            {
                // Read-only stream
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
