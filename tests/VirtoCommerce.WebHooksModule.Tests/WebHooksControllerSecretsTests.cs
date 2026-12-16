using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Moq;
using VirtoCommerce.WebhooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core;
using VirtoCommerce.WebHooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Services;
using VirtoCommerce.WebHooksModule.Web.Controllers.Api;
using Xunit;

namespace VirtoCommerce.WebhooksModule.Tests
{
    /// <summary>
    /// Receiver credentials are write-only: the API never returns them, and a masked value sent back keeps the stored one.
    /// </summary>
    public class WebHooksControllerSecretsTests
    {
        private const string WebhookId = "webhook-1";
        private const string StoredPassword = "stored-password";
        private const string StoredToken = "stored-token";
        private const string StoredHeaderValue = "stored-header-value";

        private readonly Mock<IWebHookService> _webHookServiceMock = new();
        private readonly Mock<IWebHookSearchService> _webHookSearchServiceMock = new();
        private readonly Webhook _stored = CreateStoredWebhook();
        private readonly WebHooksController _controller;

        public WebHooksControllerSecretsTests()
        {
            _webHookServiceMock.Setup(x => x.GetByIdsAsync(It.IsAny<string[]>(), It.IsAny<string>()))
                .ReturnsAsync([_stored]);
            _webHookSearchServiceMock.Setup(x => x.SearchAsync(It.IsAny<WebhookSearchCriteria>()))
                .ReturnsAsync(new WebhookSearchResult { Results = [_stored], TotalCount = 1 });

            var feedReaderMock = new Mock<IWebHookFeedReader>();
            feedReaderMock.Setup(x => x.GetSuccessCountsAsync(It.IsAny<string[]>())).ReturnsAsync(new Dictionary<string, int>());
            feedReaderMock.Setup(x => x.GetErrorCountsAsync(It.IsAny<string[]>())).ReturnsAsync(new Dictionary<string, int>());

            _controller = new WebHooksController(
                _webHookSearchServiceMock.Object,
                Mock.Of<IWebHookFeedSearchService>(),
                _webHookServiceMock.Object,
                Mock.Of<IWebHookManager>(),
                Mock.Of<IRegisteredEventStore>(x => x.GetAllEvents() == new RegisteredEvent[0]),
                Mock.Of<IWebHookFeedService>(),
                feedReaderMock.Object);
        }

        [Fact]
        public async Task GetWebhookById_ReturnsMaskedSecrets_AndLeavesTheStoredWebhookUnchanged()
        {
            var result = await _controller.GetWebhookById(WebhookId);

            var webhook = Assert.IsType<Webhook>(Assert.IsType<OkObjectResult>(result.Result).Value);
            AssertMasked(webhook);
            Assert.Equal(StoredPassword, _stored.BasicPassword);
            Assert.Equal(StoredToken, _stored.BearerToken);
            Assert.Equal(StoredHeaderValue, _stored.CustomHttpHeaderValue);
        }

        [Fact]
        public async Task Search_ReturnsMaskedSecrets_AndLeavesTheStoredWebhookUnchanged()
        {
            var result = await _controller.Search(new WebhookSearchCriteria());

            var searchResult = Assert.IsType<WebhookSearchResult>(Assert.IsType<OkObjectResult>(result.Result).Value);
            AssertMasked(searchResult.Results.Single());
            Assert.Equal(StoredPassword, _stored.BasicPassword);
        }

        [Fact]
        public async Task SaveWebhooks_MaskedSecrets_KeepTheStoredValues()
        {
            var sent = CreateStoredWebhook();
            sent.BasicPassword = ModuleConstants.SecretMask;
            sent.BearerToken = ModuleConstants.SecretMask;
            sent.CustomHttpHeaderValue = ModuleConstants.SecretMask;

            var result = await _controller.SaveWebhooks([sent]);

            Assert.IsType<OkObjectResult>(result.Result);
            _webHookServiceMock.Verify(x => x.SaveChangesAsync(It.Is<Webhook[]>(w =>
                w.Single().BasicPassword == StoredPassword &&
                w.Single().BearerToken == StoredToken &&
                w.Single().CustomHttpHeaderValue == StoredHeaderValue)), Times.Once);
        }

        [Fact]
        public async Task SaveWebhooks_NewSecrets_AreSaved_AndTheResponseMasksThem()
        {
            var sent = CreateStoredWebhook();
            sent.BasicPassword = "new-password";

            var result = await _controller.SaveWebhooks([sent]);

            var saved = Assert.IsType<Webhook[]>(Assert.IsType<OkObjectResult>(result.Result).Value);
            AssertMasked(saved.Single());
            _webHookServiceMock.Verify(x => x.SaveChangesAsync(It.Is<Webhook[]>(w => w.Single().BasicPassword == "new-password")), Times.Once);
        }

        [Fact]
        public async Task SaveWebhooks_MaskedSecretOfANewWebhook_IsNotStoredAsTheSecret()
        {
            var sent = new Webhook { Name = "New", Url = "https://receiver.example.com/hook", BearerToken = ModuleConstants.SecretMask };

            await _controller.SaveWebhooks([sent]);

            _webHookServiceMock.Verify(x => x.SaveChangesAsync(It.Is<Webhook[]>(w => w.Single().BearerToken == null)), Times.Once);
        }

        [Theory]
        [InlineData("ftp://receiver.example.com/hook")]
        [InlineData("file:///etc/passwd")]
        [InlineData("/relative/path")]
        [InlineData("not a url")]
        public async Task SaveWebhooks_UrlIsNotAbsoluteHttp_IsRefusedAndNotSaved(string url)
        {
            var sent = new Webhook { Name = "New", Url = url };

            var result = await _controller.SaveWebhooks([sent]);

            Assert.IsType<BadRequestObjectResult>(result.Result);
            _webHookServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<Webhook[]>()), Times.Never);
        }

        [Theory]
        [InlineData("a[")]
        [InlineData("$..PasswordHash")]
        [InlineData("Id")]
        [InlineData("ObjectType")]
        [InlineData("__Previous")]
        [InlineData("")]
        public async Task SaveWebhooks_PayloadPropertyNameIsNotValid_IsRefusedAndNotSaved(string propertyName)
        {
            var sent = new Webhook { Name = "New", Url = "https://receiver.example.com/hook", Payloads = [new WebHookPayload { EventPropertyName = propertyName }] };

            var result = await _controller.SaveWebhooks([sent]);

            Assert.IsType<BadRequestObjectResult>(result.Result);
            _webHookServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<Webhook[]>()), Times.Never);
        }

        [Fact]
        public async Task SaveWebhooks_DuplicatePayloadProperty_IsRefusedAndNotSaved()
        {
            var sent = new Webhook
            {
                Name = "New",
                Url = "https://receiver.example.com/hook",
                Payloads = [new WebHookPayload { EventPropertyName = "Number" }, new WebHookPayload { EventPropertyName = "number" }],
            };

            var result = await _controller.SaveWebhooks([sent]);

            Assert.IsType<BadRequestObjectResult>(result.Result);
        }

        [Fact]
        public async Task SaveWebhooks_PropertyNamesAndDottedPaths_AreSaved()
        {
            var sent = new Webhook
            {
                Name = "New",
                Url = "https://receiver.example.com/hook",
                Payloads = [new WebHookPayload { EventPropertyName = "Number" }, new WebHookPayload { EventPropertyName = "Address.City" }],
            };

            var result = await _controller.SaveWebhooks([sent]);

            Assert.IsType<OkObjectResult>(result.Result);
        }

        private static void AssertMasked(Webhook webhook)
        {
            Assert.Equal(ModuleConstants.SecretMask, webhook.BasicPassword);
            Assert.Equal(ModuleConstants.SecretMask, webhook.BearerToken);
            Assert.Equal(ModuleConstants.SecretMask, webhook.CustomHttpHeaderValue);
        }

        private static Webhook CreateStoredWebhook()
        {
            return new Webhook
            {
                Id = WebhookId,
                Name = "Receiver",
                Url = "https://receiver.example.com/hook",
                AuthType = AuthenticationType.Basic,
                BasicUsername = "user",
                BasicPassword = StoredPassword,
                BearerToken = StoredToken,
                CustomHttpHeaderName = "X-Api-Key",
                CustomHttpHeaderValue = StoredHeaderValue,
            };
        }
    }
}
