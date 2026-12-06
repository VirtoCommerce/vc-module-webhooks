using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Moq;
using VirtoCommerce.WebhooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Services;
using VirtoCommerce.WebHooksModule.Web.Controllers.Api;
using Xunit;

namespace VirtoCommerce.WebhooksModule.Tests
{
    public class WebHooksControllerSaveTests
    {
        private const string RegisteredEventId = "VirtoCommerce.Fake.Events.OrderChangedEvent";

        private readonly Mock<IWebHookService> _webHookServiceMock = new();
        private readonly WebHooksController _controller;

        public WebHooksControllerSaveTests()
        {
            var registeredEventStoreMock = new Mock<IRegisteredEventStore>();
            registeredEventStoreMock.Setup(x => x.GetAllEvents()).Returns([new RegisteredEvent { Id = RegisteredEventId, EventType = typeof(object) }]);

            _controller = new WebHooksController(
                Mock.Of<IWebHookSearchService>(),
                Mock.Of<IWebHookFeedSearchService>(),
                _webHookServiceMock.Object,
                Mock.Of<IWebHookManager>(),
                registeredEventStoreMock.Object,
                Mock.Of<IWebHookFeedService>(),
                Mock.Of<IWebHookFeedReader>());
        }

        [Theory]
        [InlineData("{{constructor.constructor('alert(1)')()}}")]
        [InlineData("VirtoCommerce.Fake.Events.UnknownEvent")]
        [InlineData("")]
        [InlineData(null)]
        public async Task SaveWebhooks_EventIsNotRegistered_IsRefusedAndNotSaved(string eventId)
        {
            var webhooks = new[]
            {
                CreateWebhook(RegisteredEventId),
                CreateWebhook(eventId),
            };

            var result = await _controller.SaveWebhooks(webhooks);

            Assert.IsType<BadRequestObjectResult>(result.Result);
            _webHookServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<Webhook[]>()), Times.Never);
        }

        [Fact]
        public async Task SaveWebhooks_NullEvent_IsRefusedAndNotSaved()
        {
            var webhook = CreateWebhook(RegisteredEventId);
            webhook.Events = [null];

            var result = await _controller.SaveWebhooks([webhook]);

            Assert.IsType<BadRequestObjectResult>(result.Result);
            _webHookServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<Webhook[]>()), Times.Never);
        }

        [Theory]
        [InlineData(RegisteredEventId)]
        [InlineData("virtocommerce.fake.events.orderchangedevent")]
        public async Task SaveWebhooks_EventIsRegistered_IsSaved(string eventId)
        {
            var webhooks = new[] { CreateWebhook(eventId) };

            var result = await _controller.SaveWebhooks(webhooks);

            Assert.IsType<OkObjectResult>(result.Result);
            _webHookServiceMock.Verify(x => x.SaveChangesAsync(webhooks), Times.Once);
        }

        [Fact]
        public async Task SaveWebhooks_WebhookWithoutEvents_IsSaved()
        {
            var webhooks = new[] { new Webhook { Name = "No events", Events = null }, new Webhook { Name = "Empty", Events = [] } };

            var result = await _controller.SaveWebhooks(webhooks);

            Assert.IsType<OkObjectResult>(result.Result);
            _webHookServiceMock.Verify(x => x.SaveChangesAsync(webhooks), Times.Once);
        }

        private static Webhook CreateWebhook(string eventId)
        {
            return new Webhook
            {
                Name = Guid.NewGuid().ToString(),
                Url = "https://receiver.example.com/hook",
                Events = [new WebhookEvent { EventId = eventId }],
            };
        }
    }
}
