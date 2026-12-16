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

        [Obsolete("Use the constructor with ILogger and IOptions<WebHookDeliveryOptions>: this one ignores the configured payload exclusions.", DiagnosticId = "VC0014", UrlFormat = "https://docs.virtocommerce.org/products/products-virto3-versions")]
        public WebHookManager(
            IEventHandlerRegistrar eventHandlerRegistrar,
            IWebHookSearchService webHookSearchService,
            IWebHookSender webHookSender)
            : this(eventHandlerRegistrar, webHookSearchService, webHookSender, NullLogger<WebHookManager>.Instance)
        {
        }

        [Obsolete("Use the constructor with ILogger and IOptions<WebHookDeliveryOptions>: this one ignores the configured payload exclusions.", DiagnosticId = "VC0014", UrlFormat = "https://docs.virtocommerce.org/products/products-virto3-versions")]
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
                if (!TryCreatePayloadEntities(eventId, domainEvent.GetEntityWithInterface<IEntity>(), out var entities))
                {
                    return;
                }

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
        /// Serializes each entity of the event once, without the properties that are never sent, for all webhooks of the event.
        /// Returns false, and logs a warning, when an entity cannot be serialized or a configured exclusion is not valid.
        /// </summary>
        private bool TryCreatePayloadEntities(string eventId, DomainEventObject<IEntity>[] entities, out PayloadEntity[] payloadEntities)
        {
            try
            {
                payloadEntities = entities
                    .Select(x => new PayloadEntity(x.NewEntry, ToPayloadObject(x.NewEntry), x.OldEntry != null ? ToPayloadObject(x.OldEntry) : null))
                    .ToArray();

                return true;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                _logger.LogWarning(ex, "Webhooks are not notified of event {EventId}: its entities cannot be prepared for a payload.", eventId);
                payloadEntities = [];

                return false;
            }
        }

        /// <summary>
        /// Builds the payload of one webhook, or returns null when the webhook's payload properties are not valid.
        /// Such a webhook is skipped, so it cannot fail the code that raised the event or the delivery to the other webhooks.
        /// </summary>
        private string TryResolvePayload(string eventId, Webhook webHook, PayloadEntity[] entities)
        {
            try
            {
                var propertyNames = GetPayloadPropertyNames(webHook);

                return JsonConvert.SerializeObject(entities.Select(x => ResolveEventPropertiesFromEventEntity(propertyNames, x)).ToList());
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                _logger.LogWarning(ex, "Webhook {WebhookId} is skipped for event {EventId}: its payload properties cannot be read from the event.", webHook.Id, eventId);

                return null;
            }
        }

        private static string[] GetPayloadPropertyNames(Webhook webHook)
        {
            var propertyNames = (webHook.Payloads ?? []).Select(x => x?.EventPropertyName).ToArray();
            var invalidNames = propertyNames.Where(x => !WebHookPayloadProperties.IsValidName(x)).ToArray();
            if (invalidNames.Length > 0)
            {
                throw new ArgumentException($"Payload property names that are not valid: {string.Join(", ", invalidNames)}.", nameof(webHook));
            }

            return propertyNames;
        }

        /// <summary>
        /// Takes the webhook's payload properties from the entity, read by name. The entity's serialized form has
        /// the properties that are never sent (secrets of users and other excluded properties) removed already.
        /// </summary>
        private static Dictionary<string, JToken> ResolveEventPropertiesFromEventEntity(string[] propertyNames, PayloadEntity entity)
        {
            var currentResult = new Dictionary<string, JToken>
            {
                // Add Generic Properties ObjectType and Id
                { WebHookPayloadProperties.ObjectTypeProperty, JToken.FromObject(entity.Entry.GetType().FullName) },
                { WebHookPayloadProperties.IdProperty, entity.Entry.Id != null ? JToken.FromObject(entity.Entry.Id) : JValue.CreateNull() }
            };

            // Add properties from new entity
            foreach (var propertyName in propertyNames)
            {
                currentResult.Add(propertyName, WebHookPayloadProperties.Read(entity.NewObject, propertyName));
            }

            // Add properties from old entity
            if (entity.OldObject != null)
            {
                var oldEntryObject = new JObject();
                foreach (var propertyName in propertyNames)
                {
                    oldEntryObject[propertyName] = WebHookPayloadProperties.Read(entity.OldObject, propertyName);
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

        /// <summary>
        /// An entity of the event with its serialized new and old forms, shared by all webhooks of the event.
        /// </summary>
        private sealed record PayloadEntity(IEntity Entry, JObject NewObject, JObject OldObject);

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
