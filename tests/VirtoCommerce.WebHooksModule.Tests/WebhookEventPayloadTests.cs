using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Newtonsoft.Json.Linq;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.Jobs;
using VirtoCommerce.WebhooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Services;
using VirtoCommerce.WebHooksModule.Data.BackgroundJobs;
using VirtoCommerce.WebHooksModule.Data.Services;
using Xunit;

namespace VirtoCommerce.WebhooksModule.Tests
{
    public class WebhookEventPayloadTests
    {
        [Fact]
        public async Task PayloadExtracting_SuccessfulExtractedPayload()
        {
            // Arrange
            var mockedRegisteredEventStore = new Mock<IRegisteredEventStore>();

            mockedRegisteredEventStore.Setup(x => x.GetAllEvents()).Returns(new[] { new RegisteredEvent { EventType = typeof(FakeEvent), Id = new Guid().ToString() } });

            var fakeHandlerRegistrar = new FakeHandlerRegistrar();

            var mockedWebHookSearchService = new Mock<IWebHookSearchService>();

            mockedWebHookSearchService.Setup(x => x.SearchAsync(It.IsAny<WebhookSearchCriteria>())).ReturnsAsync(
                new WebhookSearchResult
                {
                    Results = new List<Webhook>
                    {
                        new Webhook
                        {
                            Id = "webhook1",
                            Payloads = new[] { new WebHookPayload { EventPropertyName = "Number", } },
                        }
                    },
                    TotalCount = 1,
                });

            var mockedBackgroundJob = new Mock<IBackgroundJob>();

            var webHookRequest = default(WebhookRequest);

            mockedBackgroundJob.Setup(x => x.Enqueue<NotifyWebhookJob>(It.IsAny<object>(), It.IsAny<EnqueueOptions>(), It.IsAny<CancellationToken>()))
                .Callback<object, EnqueueOptions, CancellationToken>((payload, options, token) => webHookRequest = (WebhookRequest)payload)
                .ReturnsAsync("job-id");

            var serviceProvider = new ServiceCollection()
                .AddScoped(_ => mockedBackgroundJob.Object)
                .BuildServiceProvider();
            BackgroundJob.Initialize(serviceProvider);

            var requestBody = string.Empty;
            var mockedWebHookSender = new Mock<IWebHookSender>();

            var webhookManager = CreateManager(fakeHandlerRegistrar, mockedWebHookSearchService.Object, mockedWebHookSender.Object);

            // Act
            webhookManager.SubscribeToAllEvents();

            var eventHandler = fakeHandlerRegistrar.Handlers.First();

            await ((ICancellableEventHandler<DomainEvent>)eventHandler).Handle(new FakeEvent(new[]{ new GenericChangedEntry<FakeEntity>(new FakeEntity
            {
                Id = Guid.NewGuid().ToString(),
                Number = 15M,
                Values = new []{ "Value1", "Value2" },
            }, EntryState.Added)}), CancellationToken.None);

            var result = JArray.Parse(webHookRequest.WebhooksPayload.First().Value).First;

            // Assert
            Assert.Equal(typeof(FakeEntity).FullName, result["ObjectType"].ToString());
            Assert.Equal("15", result[nameof(FakeEntity.Number)].ToString());
            Assert.NotNull(result[nameof(FakeEntity.Id)]);
            Assert.Null(result[nameof(FakeEntity.Values)]);
        }

        [Fact]
        public async Task PayloadExtracting_OldEntry_SuccessfulExtractedPayload()
        {
            // Arrange
            var mockedRegisteredEventStore = new Mock<IRegisteredEventStore>();

            mockedRegisteredEventStore.Setup(x => x.GetAllEvents()).Returns(new[] { new RegisteredEvent { EventType = typeof(FakeEvent), Id = new Guid().ToString() } });

            var fakeHandlerRegistrar = new FakeHandlerRegistrar();

            var mockedWebHookSearchService = new Mock<IWebHookSearchService>();

            mockedWebHookSearchService.Setup(x => x.SearchAsync(It.IsAny<WebhookSearchCriteria>())).ReturnsAsync(
                new WebhookSearchResult
                {
                    Results = new List<Webhook>
                    {
                        new Webhook
                        {
                            Id = "webhook1",
                            Payloads = new[] { new WebHookPayload { EventPropertyName = "Number", } },
                        }
                    },
                    TotalCount = 1,
                });

            var mockedBackgroundJob = new Mock<IBackgroundJob>();

            var webHookRequest = default(WebhookRequest);

            mockedBackgroundJob.Setup(x => x.Enqueue<NotifyWebhookJob>(It.IsAny<object>(), It.IsAny<EnqueueOptions>(), It.IsAny<CancellationToken>()))
                .Callback<object, EnqueueOptions, CancellationToken>((payload, options, token) => webHookRequest = (WebhookRequest)payload)
                .ReturnsAsync("job-id");

            var serviceProvider = new ServiceCollection()
                .AddScoped(_ => mockedBackgroundJob.Object)
                .BuildServiceProvider();
            BackgroundJob.Initialize(serviceProvider);

            var requestBody = string.Empty;
            var mockedWebHookSender = new Mock<IWebHookSender>();

            var webhookManager = CreateManager(fakeHandlerRegistrar, mockedWebHookSearchService.Object, mockedWebHookSender.Object);

            // Act
            webhookManager.SubscribeToAllEvents();

            var eventHandler = fakeHandlerRegistrar.Handlers.First();

            var entityId = Guid.NewGuid().ToString();

            await ((ICancellableEventHandler<DomainEvent>)eventHandler).Handle(new FakeEvent(new[]{ new GenericChangedEntry<FakeEntity>(new FakeEntity
            {
                Id = entityId,
                Number = 15M,
                Values = new []{ "Value1", "Value2" },
            },
            new FakeEntity
            {
                Id = Guid.NewGuid().ToString(),
                Number = 14M,
                Values = new []{ "Value1", "Value2" },
            }
            , EntryState.Modified)}), CancellationToken.None);

            var result = JArray.Parse(webHookRequest.WebhooksPayload.First().Value).First;

            // Assert
            Assert.Equal(typeof(FakeEntity).FullName, result["ObjectType"].ToString());
            Assert.Equal("15", result[nameof(FakeEntity.Number)].ToString());
            Assert.Equal("14", result.SelectToken("__Previous.Number").ToString());
            Assert.NotNull(result[nameof(FakeEntity.Id)]);
            Assert.Null(result[nameof(FakeEntity.Values)]);
        }

        [Theory]
        [InlineData("a[")]
        [InlineData("(")]
        [InlineData("ObjectType")]
        [InlineData("Id")]
        public async Task HandleEvent_PayloadOfOneWebhookCannotBeBuilt_SkipsItAndNotifiesTheOthers(string invalidPropertyName)
        {
            // Arrange
            var fakeHandlerRegistrar = new FakeHandlerRegistrar();
            var mockedWebHookSearchService = new Mock<IWebHookSearchService>();
            mockedWebHookSearchService.Setup(x => x.SearchAsync(It.IsAny<WebhookSearchCriteria>())).ReturnsAsync(
                new WebhookSearchResult
                {
                    Results = new List<Webhook>
                    {
                        new Webhook { Id = "invalid", Payloads = new[] { new WebHookPayload { EventPropertyName = invalidPropertyName } } },
                        new Webhook { Id = "valid", Payloads = new[] { new WebHookPayload { EventPropertyName = "Number" } } },
                    },
                    TotalCount = 2,
                });

            var webHookRequest = default(WebhookRequest);
            var mockedBackgroundJob = new Mock<IBackgroundJob>();
            mockedBackgroundJob.Setup(x => x.Enqueue<NotifyWebhookJob>(It.IsAny<object>(), It.IsAny<EnqueueOptions>(), It.IsAny<CancellationToken>()))
                .Callback<object, EnqueueOptions, CancellationToken>((payload, options, token) => webHookRequest = (WebhookRequest)payload)
                .ReturnsAsync("job-id");
            BackgroundJob.Initialize(new ServiceCollection().AddScoped(_ => mockedBackgroundJob.Object).BuildServiceProvider());

            var webhookManager = CreateManager(fakeHandlerRegistrar, mockedWebHookSearchService.Object, new Mock<IWebHookSender>().Object);
            webhookManager.SubscribeToAllEvents();
            var eventHandler = (ICancellableEventHandler<DomainEvent>)fakeHandlerRegistrar.Handlers.First();

            // Act
            await eventHandler.Handle(new FakeEvent(new[] { new GenericChangedEntry<FakeEntity>(new FakeEntity { Id = "entity1", Number = 15M }, EntryState.Added) }), CancellationToken.None);

            // Assert
            Assert.NotNull(webHookRequest);
            Assert.Equal(["valid"], webHookRequest.WebHooks.Select(x => x.Id));
            Assert.Equal(["valid"], webHookRequest.WebhooksPayload.Keys);
            Assert.Equal("15", JArray.Parse(webHookRequest.WebhooksPayload["valid"]).First[nameof(FakeEntity.Number)].ToString());
        }

        [Fact]
        public async Task HandleEvent_NoPayloadCanBeBuilt_EnqueuesNothing()
        {
            // Arrange
            var fakeHandlerRegistrar = new FakeHandlerRegistrar();
            var mockedWebHookSearchService = new Mock<IWebHookSearchService>();
            mockedWebHookSearchService.Setup(x => x.SearchAsync(It.IsAny<WebhookSearchCriteria>())).ReturnsAsync(
                new WebhookSearchResult
                {
                    Results = new List<Webhook> { new Webhook { Id = "invalid", Payloads = new[] { new WebHookPayload { EventPropertyName = "a[" } } } },
                    TotalCount = 1,
                });

            var mockedBackgroundJob = new Mock<IBackgroundJob>();
            BackgroundJob.Initialize(new ServiceCollection().AddScoped(_ => mockedBackgroundJob.Object).BuildServiceProvider());

            var webhookManager = CreateManager(fakeHandlerRegistrar, mockedWebHookSearchService.Object, new Mock<IWebHookSender>().Object);
            webhookManager.SubscribeToAllEvents();
            var eventHandler = (ICancellableEventHandler<DomainEvent>)fakeHandlerRegistrar.Handlers.First();

            // Act
            await eventHandler.Handle(new FakeEvent(new[] { new GenericChangedEntry<FakeEntity>(new FakeEntity { Id = "entity1", Number = 15M }, EntryState.Added) }), CancellationToken.None);

            // Assert
            mockedBackgroundJob.Verify(x => x.Enqueue<NotifyWebhookJob>(It.IsAny<object>(), It.IsAny<EnqueueOptions>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task HandleEvent_UserSecrets_AreNotSentEvenWhenSelected()
        {
            // Arrange
            var fakeHandlerRegistrar = new FakeHandlerRegistrar();
            var mockedWebHookSearchService = new Mock<IWebHookSearchService>();
            mockedWebHookSearchService.Setup(x => x.SearchAsync(It.IsAny<WebhookSearchCriteria>())).ReturnsAsync(
                new WebhookSearchResult
                {
                    Results = new List<Webhook>
                    {
                        new Webhook
                        {
                            Id = "webhook1",
                            Payloads = new[]
                            {
                                new WebHookPayload { EventPropertyName = nameof(FakeUser.UserName) },
                                new WebHookPayload { EventPropertyName = nameof(FakeUser.PasswordHash) },
                                new WebHookPayload { EventPropertyName = nameof(FakeUser.SecurityStamp) },
                                new WebHookPayload { EventPropertyName = nameof(FakeUser.Accounts) },
                            },
                        }
                    },
                    TotalCount = 1,
                });

            var webHookRequest = default(WebhookRequest);
            var mockedBackgroundJob = new Mock<IBackgroundJob>();
            mockedBackgroundJob.Setup(x => x.Enqueue<NotifyWebhookJob>(It.IsAny<object>(), It.IsAny<EnqueueOptions>(), It.IsAny<CancellationToken>()))
                .Callback<object, EnqueueOptions, CancellationToken>((payload, options, token) => webHookRequest = (WebhookRequest)payload)
                .ReturnsAsync("job-id");
            BackgroundJob.Initialize(new ServiceCollection().AddScoped(_ => mockedBackgroundJob.Object).BuildServiceProvider());

            var webhookManager = CreateManager(fakeHandlerRegistrar, mockedWebHookSearchService.Object, new Mock<IWebHookSender>().Object);
            webhookManager.SubscribeToAllEvents();
            var eventHandler = (ICancellableEventHandler<DomainEvent>)fakeHandlerRegistrar.Handlers.First(x => x is ICancellableEventHandler<DomainEvent>);

            static FakeUser CreateUser(string hash) => new FakeUser
            {
                Id = "user1",
                UserName = "buyer",
                PasswordHash = hash,
                SecurityStamp = "stamp-" + hash,
                Accounts = new[] { new FakeAccount { Login = "buyer", PasswordHash = hash } },
            };

            // Act
            await eventHandler.Handle(new FakeUserEvent(new[] { new GenericChangedEntry<FakeUser>(CreateUser("new-hash"), CreateUser("old-hash"), EntryState.Modified) }), CancellationToken.None);

            // Assert
            var payload = webHookRequest.WebhooksPayload["webhook1"];
            Assert.DoesNotContain("new-hash", payload);
            Assert.DoesNotContain("old-hash", payload);
            var result = JArray.Parse(payload).First;
            Assert.Equal("buyer", result[nameof(FakeUser.UserName)].ToString());
            Assert.Equal("buyer", result.SelectToken("Accounts[0].Login").ToString());
        }

        [Fact]
        public async Task HandleEvent_ConfiguredExclusions_AreNotSent()
        {
            // Arrange
            var fakeHandlerRegistrar = new FakeHandlerRegistrar();
            var mockedWebHookSearchService = new Mock<IWebHookSearchService>();
            mockedWebHookSearchService.Setup(x => x.SearchAsync(It.IsAny<WebhookSearchCriteria>())).ReturnsAsync(
                new WebhookSearchResult
                {
                    Results = new List<Webhook>
                    {
                        new Webhook
                        {
                            Id = "webhook1",
                            Payloads = new[]
                            {
                                new WebHookPayload { EventPropertyName = nameof(FakeEntity.Number) },
                                new WebHookPayload { EventPropertyName = nameof(FakeEntity.Values) },
                            },
                        }
                    },
                    TotalCount = 1,
                });

            var webHookRequest = default(WebhookRequest);
            var mockedBackgroundJob = new Mock<IBackgroundJob>();
            mockedBackgroundJob.Setup(x => x.Enqueue<NotifyWebhookJob>(It.IsAny<object>(), It.IsAny<EnqueueOptions>(), It.IsAny<CancellationToken>()))
                .Callback<object, EnqueueOptions, CancellationToken>((payload, options, token) => webHookRequest = (WebhookRequest)payload)
                .ReturnsAsync("job-id");
            BackgroundJob.Initialize(new ServiceCollection().AddScoped(_ => mockedBackgroundJob.Object).BuildServiceProvider());

            var deliveryOptions = new WebHookDeliveryOptions { ExcludedPayloadProperties = [nameof(FakeEntity.Number)] };
            deliveryOptions.ExcludedPayloadPaths[typeof(FakeEntity).FullName] = ["$.Values"];
            var webhookManager = new WebHookManager(fakeHandlerRegistrar, mockedWebHookSearchService.Object, new Mock<IWebHookSender>().Object,
                NullLogger<WebHookManager>.Instance, Options.Create(deliveryOptions));
            webhookManager.SubscribeToAllEvents();
            var eventHandler = (ICancellableEventHandler<DomainEvent>)fakeHandlerRegistrar.Handlers.First(x => x is ICancellableEventHandler<DomainEvent>);

            // Act
            await eventHandler.Handle(new FakeEvent(new[] { new GenericChangedEntry<FakeEntity>(new FakeEntity { Id = "entity1", Number = 15M, Values = ["secret"] }, EntryState.Added) }), CancellationToken.None);

            // Assert
            var result = JArray.Parse(webHookRequest.WebhooksPayload["webhook1"]).First;
            Assert.Equal(JTokenType.Null, result[nameof(FakeEntity.Number)].Type);
            Assert.Equal(JTokenType.Null, result[nameof(FakeEntity.Values)].Type);
            Assert.Equal("entity1", result[nameof(FakeEntity.Id)].ToString());
        }

        [Fact]
        public void GetEventObjectProperties_UserSecrets_AreNotOffered()
        {
            var properties = new RegisteredEventStore(Options.Create(new WebHookDeliveryOptions())).GetEventObjectProperties(typeof(FakeUserEvent).FullName).Properties;

            Assert.Contains(nameof(FakeUser.UserName), properties);
            Assert.DoesNotContain(nameof(FakeUser.PasswordHash), properties);
            Assert.DoesNotContain(nameof(FakeUser.SecurityStamp), properties);
        }

        public class FakeUser : IEntity
        {
            public string Id { get; set; }
            public string UserName { get; set; }
            public string PasswordHash { get; set; }
            public string SecurityStamp { get; set; }
            public FakeAccount[] Accounts { get; set; }
        }

        public class FakeAccount
        {
            public string Login { get; set; }
            public string PasswordHash { get; set; }
        }

        public class FakeUserEvent : GenericChangedEntryEvent<FakeUser>
        {
            public FakeUserEvent(IEnumerable<GenericChangedEntry<FakeUser>> changedEntries)
            : base(changedEntries)
            {
            }
        }

        [Fact]
        public async Task HandleEvent_EntityWithoutId_SendsANullId_AndReadsNamesExactly()
        {
            // Arrange
            var fakeHandlerRegistrar = new FakeHandlerRegistrar();
            var mockedWebHookSearchService = new Mock<IWebHookSearchService>();
            mockedWebHookSearchService.Setup(x => x.SearchAsync(It.IsAny<WebhookSearchCriteria>())).ReturnsAsync(
                new WebhookSearchResult
                {
                    Results = new List<Webhook>
                    {
                        new Webhook
                        {
                            Id = "webhook1",
                            Payloads = new[] { new WebHookPayload { EventPropertyName = "Number" }, new WebHookPayload { EventPropertyName = "number" } },
                        }
                    },
                    TotalCount = 1,
                });

            var webHookRequest = default(WebhookRequest);
            var mockedBackgroundJob = new Mock<IBackgroundJob>();
            mockedBackgroundJob.Setup(x => x.Enqueue<NotifyWebhookJob>(It.IsAny<object>(), It.IsAny<EnqueueOptions>(), It.IsAny<CancellationToken>()))
                .Callback<object, EnqueueOptions, CancellationToken>((payload, options, token) => webHookRequest = (WebhookRequest)payload)
                .ReturnsAsync("job-id");
            BackgroundJob.Initialize(new ServiceCollection().AddScoped(_ => mockedBackgroundJob.Object).BuildServiceProvider());

            var webhookManager = CreateManager(fakeHandlerRegistrar, mockedWebHookSearchService.Object, new Mock<IWebHookSender>().Object);
            webhookManager.SubscribeToAllEvents();
            var eventHandler = (ICancellableEventHandler<DomainEvent>)fakeHandlerRegistrar.Handlers.First(x => x is ICancellableEventHandler<DomainEvent>);

            // Act
            await eventHandler.Handle(new FakeEvent(new[] { new GenericChangedEntry<FakeEntity>(new FakeEntity { Id = null, Number = 15M }, EntryState.Added) }), CancellationToken.None);

            // Assert
            var result = JArray.Parse(webHookRequest.WebhooksPayload["webhook1"]).First;
            Assert.Equal(JTokenType.Null, result[nameof(FakeEntity.Id)].Type);
            Assert.Equal("15", result["Number"].ToString());
            Assert.Equal(JTokenType.Null, result["number"].Type);
        }

        private static WebHookManager CreateManager(IEventHandlerRegistrar eventHandlerRegistrar, IWebHookSearchService webHookSearchService, IWebHookSender webHookSender)
        {
            return new WebHookManager(eventHandlerRegistrar, webHookSearchService, webHookSender, NullLogger<WebHookManager>.Instance, Options.Create(new WebHookDeliveryOptions()));
        }

        public class FakeEntity : IEntity
        {
            public string Id { get; set; }
            public decimal Number { get; set; }
            public string[] Values { get; set; }
        }

        public class FakeEvent : GenericChangedEntryEvent<FakeEntity>
        {
            public FakeEvent(IEnumerable<GenericChangedEntry<FakeEntity>> changedEntries)
            : base(changedEntries)
            {

            }
        }
    }
}
