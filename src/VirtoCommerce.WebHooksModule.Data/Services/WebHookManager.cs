using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.Jobs;
using VirtoCommerce.WebhooksModule.Core.Extensions;
using VirtoCommerce.WebhooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Services;
using VirtoCommerce.WebHooksModule.Data.BackgroundJobs;
using VirtoCommerce.WebHooksModule.Data.Utils;

namespace VirtoCommerce.WebHooksModule.Data.Services
{
    public class WebHookManager : IWebHookManager, ICancellableEventHandler<DomainEvent>
    {
        private const int _webhooksPerButch = 20;

        private readonly IEventHandlerRegistrar _eventHandlerRegistrar;
        private readonly IWebHookSearchService _webHookSearchService;
        private readonly IWebHookSender _webHookSender;
        private readonly ILogger<WebHookManager> _logger;
        private readonly WebHookDeliveryOptions _deliveryOptions;

        public WebHookManager(
            IEventHandlerRegistrar eventHandlerRegistrar,
            IWebHookSearchService webHookSearchService,
            IWebHookSender webHookSender)
            : this(eventHandlerRegistrar, webHookSearchService, webHookSender, NullLogger<WebHookManager>.Instance)
        {
        }

        public WebHookManager(
            IEventHandlerRegistrar eventHandlerRegistrar,
            IWebHookSearchService webHookSearchService,
            IWebHookSender webHookSender,
            ILogger<WebHookManager> logger)
            : this(eventHandlerRegistrar, webHookSearchService, webHookSender, logger, Options.Create(new WebHookDeliveryOptions()))
        {
        }

        public WebHookManager(
            IEventHandlerRegistrar eventHandlerRegistrar,
            IWebHookSearchService webHookSearchService,
            IWebHookSender webHookSender,
            ILogger<WebHookManager> logger,
            IOptions<WebHookDeliveryOptions> deliveryOptions)
        {
            _eventHandlerRegistrar = eventHandlerRegistrar;
            _webHookSearchService = webHookSearchService;
            _webHookSender = webHookSender;
            _logger = logger;
            _deliveryOptions = deliveryOptions.Value;
        }

        /// <inheritdoc />
        public virtual void SubscribeToAllEvents()
        {
            _eventHandlerRegistrar.RegisterEventHandler(this);
        }

        public virtual async Task<int> NotifyAsync(WebhookRequest request, CancellationToken cancellationToken)
        {
            var webhooksCount = request.WebHooks.Count;
            var tasks = new List<Task<WebhookSendResponse>>();

            for (var i = 0; i < webhooksCount; i += _webhooksPerButch)
            {
                // TechDebt: Here we could create a lot of tasks. Need to add throttling. Also need to decrease pool threads usage.
                tasks.AddRange(request.WebHooks.Skip(i).Take(_webhooksPerButch)
                        .Select(x => Task.Run(() => NotifyWebHook(request.EventId, request.WebhooksPayload?.FirstOrDefault(r => r.Key.EqualsIgnoreCase(x.Id)).Value, x, cancellationToken), cancellationToken))
                        .ToArray());
            }

            await Task.WhenAll(tasks);

            return request.WebHooks.Count;
        }

        /// <inheritdoc />
        public virtual Task<WebhookSendResponse> VerifyWebHookAsync(Webhook webHook)
        {
            throw new NotImplementedException();
        }


        public Task Handle(DomainEvent message, CancellationToken cancellationToken = default)
        {
            return HandleEvent(message, cancellationToken);
        }

        protected virtual async Task HandleEvent(DomainEvent domainEvent, CancellationToken cancellationToken)
        {
            var eventId = domainEvent.GetType().FullName;
            var criteria = new WebhookSearchCriteria()
            {
                IsActive = true,
                EventIds = [eventId],
                Skip = 0,
                Take = int.MaxValue,
                ResponseGroup = WebhookResponseGroup.Info.ToString()
            };

            var webHookSearchResult = await _webHookSearchService.SearchAsync(criteria);

            if (webHookSearchResult.TotalCount > 0)
            {
                var webhooksPayload = new Dictionary<string, string>();
                var webHooks = new List<Webhook>();
                var entities = domainEvent.GetEntityWithInterface<IEntity>();

                foreach (var webHook in webHookSearchResult.Results)
                {
                    var payload = TryResolvePayload(eventId, webHook, entities);
                    if (payload != null)
                    {
                        webhooksPayload.Add(webHook.Id, payload);
                        webHooks.Add(webHook);
                    }
                }

                if (webHooks.Count == 0)
                {
                    return;
                }

                var request = new WebhookRequest
                {
                    EventId = eventId,
                    WebhooksPayload = webhooksPayload,
                    WebHooks = webHooks
                };

                await BackgroundJob.Enqueue<NotifyWebhookJob>(request, cancellationToken: cancellationToken);
            }
        }

        /// <summary>
        /// Builds the payload of one webhook, or returns null when the webhook's payload properties cannot be read
        /// from the event's entities. Such a webhook is skipped, so it cannot fail the code that raised the event
        /// or the delivery to the other webhooks.
        /// </summary>
        private string TryResolvePayload(string eventId, Webhook webHook, DomainEventObject<IEntity>[] entities)
        {
            try
            {
                return JsonConvert.SerializeObject(ResolveEventPropertiesFromEventEntities(webHook, entities));
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                _logger.LogWarning(ex, "Webhook {WebhookId} is skipped for event {EventId}: its payload properties cannot be read from the event.", webHook.Id, eventId);

                return null;
            }
        }

        private List<Dictionary<string, JToken>> ResolveEventPropertiesFromEventEntities(Webhook webHook, DomainEventObject<IEntity>[] entities)
        {
            var entityPayload = new List<Dictionary<string, JToken>>();

            foreach (var entity in entities)
            {
                var currentResult = ResolveEventPropertiesFromEventEntity(webHook, entity);
                entityPayload.Add(currentResult);
            }

            return entityPayload;
        }

        /// <summary>
        /// Takes the webhook's payload properties from the entity, read by name, after the properties that are never sent
        /// (secrets of users and other excluded properties) are removed.
        /// </summary>
        private Dictionary<string, JToken> ResolveEventPropertiesFromEventEntity(Webhook webHook, DomainEventObject<IEntity> entity)
        {
            var propertyNames = webHook.Payloads.Select(x => x.EventPropertyName).ToArray();
            var invalidNames = propertyNames.Where(x => !WebHookPayloadProperties.IsValidName(x)).ToArray();
            if (invalidNames.Length > 0)
            {
                throw new ArgumentException($"Payload property names that are not valid: {string.Join(", ", invalidNames)}.", nameof(webHook));
            }

            var jObject = ToPayloadObject(entity.NewEntry);
            var currentResult = new Dictionary<string, JToken>
            {
                // Add Generic Properties ObjectType and Id
                { WebHookPayloadProperties.ObjectTypeProperty, JToken.FromObject(entity.NewEntry.GetType().FullName) },
                { WebHookPayloadProperties.IdProperty, JToken.FromObject(entity.NewEntry.Id ?? string.Empty) }
            };

            // Add properties from new entity
            foreach (var propertyName in propertyNames)
            {
                currentResult.Add(propertyName, WebHookPayloadProperties.Read(jObject, propertyName));
            }

            // Add properties from old entity
            if (entity.OldEntry != null)
            {
                var oldEntryObject = new JObject();
                var jOldObject = ToPayloadObject(entity.OldEntry);
                foreach (var propertyName in propertyNames)
                {
                    oldEntryObject[propertyName] = WebHookPayloadProperties.Read(jOldObject, propertyName);
                }
                currentResult.Add(WebHookPayloadProperties.PreviousProperty, oldEntryObject);
            }

            return currentResult;
        }

        private JObject ToPayloadObject(IEntity entry)
        {
            var jObject = JObject.FromObject(entry);
            WebHookPayloadProperties.RemoveExcluded(jObject, entry.GetType(), _deliveryOptions);

            return jObject;
        }

        protected virtual async Task<WebhookSendResponse> NotifyWebHook(string eventId, string webHookPayload, Webhook webHook, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var webHookWorkItem = new WebhookWorkItem()
            {
                EventId = eventId,
                WebHook = webHook,
            };

            webHook.RequestParams = new WebhookHttpParams
            {
                Body = webHookPayload,
            };

            var response = await _webHookSender.SendWebHookAsync(webHookWorkItem);

            return response;
        }
    }
}
