using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.WebhooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core;
using VirtoCommerce.WebHooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Services;
using VirtoCommerce.WebHooksModule.Data.Utils;

namespace VirtoCommerce.WebHooksModule.Web.Controllers.Api
{
    [Route("api/webhooks")]
    [Authorize]
    public class WebHooksController : Controller
    {
        private readonly IWebHookSearchService _webHookSearchService;
        private readonly IWebHookFeedSearchService _webHookFeedSearchService;
        private readonly IWebHookService _webHookService;
        private readonly IWebHookManager _webHookManager;
        private readonly IRegisteredEventStore _registeredEventStore;
        private readonly IWebHookFeedService _webHookFeedService;
        private readonly IWebHookFeedReader _webHookFeedReader;

        public WebHooksController(IWebHookSearchService webHookSearchService,
            IWebHookFeedSearchService webHookFeedSearchService,
            IWebHookService webHookService,
            IWebHookManager webHookManager,
            IRegisteredEventStore registeredEventStore,
            IWebHookFeedService webHookFeedService,
            IWebHookFeedReader webHookFeedReader)
        {
            _webHookSearchService = webHookSearchService;
            _webHookFeedSearchService = webHookFeedSearchService;
            _webHookService = webHookService;
            _webHookManager = webHookManager;
            _registeredEventStore = registeredEventStore;
            _webHookFeedService = webHookFeedService;
            _webHookFeedReader = webHookFeedReader;
        }

        // GET: api/webhooks/:id
        /// <summary>
        /// Gets <see cref="Webhook"/> by id.
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        [HttpGet]
        [Route("{id}")]
        [Authorize(ModuleConstants.Security.Permissions.Read)]
        public async Task<ActionResult<Webhook>> GetWebhookById(string id)
        {
            var result = await _webHookService.GetByIdsAsync(new[] { id });
            var webhook = result?.FirstOrDefault();

            return Ok(webhook != null ? WithMaskedSecrets(webhook) : null);
        }

        /// <summary>
        /// Searches webhooks by certain criteria
        /// </summary>
        /// <param name="criteria"></param>
        /// <returns></returns>
        [HttpPost]
        [Route("search")]
        [Authorize(ModuleConstants.Security.Permissions.Read)]
        public async Task<ActionResult<WebhookSearchResult>> Search([FromBody] WebhookSearchCriteria criteria)
        {
            var result = await _webHookSearchService.SearchAsync(criteria);
            var webHookIds = result.Results.Select(x => x.Id).ToArray();
            var webHookSuccessCounts = await _webHookFeedReader.GetSuccessCountsAsync(webHookIds);
            var webHookErrorCounts = await _webHookFeedReader.GetErrorCountsAsync(webHookIds);

            foreach (var webHook in result.Results)
            {
                webHook.SuccessCount = webHookSuccessCounts.FirstOrDefault(w => w.Key.EqualsIgnoreCase(webHook.Id)).Value;
                webHook.ErrorCount = webHookErrorCounts.FirstOrDefault(w => w.Key.EqualsIgnoreCase(webHook.Id)).Value;
            }

            result.Results = result.Results.Select(WithMaskedSecrets).ToList();

            return Ok(result);
        }

        /// <summary>
        /// Searches webhook logs by certain criteria
        /// </summary>
        /// <param name="criteria"></param>
        /// <returns></returns>
        [HttpPost]
        [Route("feed/search")]
        [Authorize(ModuleConstants.Security.Permissions.ReadFeed)]
        public async Task<ActionResult<WebHookFeedSearchResult>> SearchWebhookFeed([FromBody] WebhookFeedSearchCriteria criteria)
        {
            var result = await _webHookFeedSearchService.SearchAsync(criteria);

            return Ok(result);
        }

        /// <summary>
        /// Delete webHookFeeds by ids.
        /// </summary>
        /// <param name="ids">WebHook Feeds ids to delete.</param>
        /// <returns></returns>
        [HttpDelete]
        [Route("feed")]
        [Authorize(ModuleConstants.Security.Permissions.Delete)]
        public async Task<ActionResult> DeleteWebHookFeeds([FromQuery] string[] ids)
        {
            await _webHookFeedService.DeleteByIdsAsync(ids);

            return Ok();
        }

        /// <summary>
        /// Creates or updates the webhooks.
        /// </summary>
        /// <param name="webhooks">Webhooks to save.</param>
        /// <returns></returns>
        [HttpPost]
        [Route("")]
        [Authorize(ModuleConstants.Security.Permissions.Update)]
        public async Task<ActionResult<Webhook[]>> SaveWebhooks([FromBody] Webhook[] webhooks)
        {
            if (!HasOnlyRegisteredEvents(webhooks))
            {
                return BadRequest("A webhook can subscribe to registered events only.");
            }

            if (!HasValidUrls(webhooks))
            {
                return BadRequest("A webhook URL must be an absolute http or https address.");
            }

            if (!HasValidPayloadProperties(webhooks))
            {
                return BadRequest("Payload properties must be distinct property names or dotted paths, other than Id, ObjectType and __Previous.");
            }

            await KeepStoredSecretsAsync(webhooks);
            await _webHookService.SaveChangesAsync(webhooks);

            return Ok(webhooks.Select(WithMaskedSecrets).ToArray());
        }

        /// <summary>
        /// Returns a copy of the webhook whose receiver secrets are replaced with <see cref="ModuleConstants.SecretMask"/>:
        /// the secrets are write-only.
        /// </summary>
        protected virtual Webhook WithMaskedSecrets(Webhook webhook)
        {
            var result = (Webhook)webhook.Clone();
            result.BasicPassword = Mask(webhook.BasicPassword);
            result.BearerToken = Mask(webhook.BearerToken);
            result.CustomHttpHeaderValue = Mask(webhook.CustomHttpHeaderValue);

            return result;
        }

        /// <summary>
        /// A receiver secret sent back as <see cref="ModuleConstants.SecretMask"/> keeps the stored value; a new webhook has none.
        /// </summary>
        protected virtual async Task KeepStoredSecretsAsync(IList<Webhook> webhooks)
        {
            var maskedWebhooks = webhooks.Where(HasMaskedSecret).ToList();
            if (maskedWebhooks.Count == 0)
            {
                return;
            }

            var ids = maskedWebhooks.Where(x => !string.IsNullOrEmpty(x.Id)).Select(x => x.Id).Distinct().ToArray();
            var stored = ids.Length > 0 ? await _webHookService.GetByIdsAsync(ids, WebhookResponseGroup.Info.ToString()) : [];

            foreach (var webhook in maskedWebhooks)
            {
                RestoreSecrets(webhook, stored?.FirstOrDefault(x => x.Id.EqualsIgnoreCase(webhook.Id)));
            }
        }

        /// <summary>
        /// Checks that every webhook URL is an absolute http or https address. A webhook without a URL is not delivered.
        /// </summary>
        protected virtual bool HasValidUrls(IEnumerable<Webhook> webhooks)
        {
            return (webhooks ?? [])
                .Where(x => !string.IsNullOrEmpty(x?.Url))
                .All(x => Uri.TryCreate(x.Url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps));
        }

        /// <summary>
        /// Checks that the payload properties of every webhook are distinct, valid names (see <see cref="WebHookPayloadProperties.IsValidName"/>).
        /// </summary>
        protected virtual bool HasValidPayloadProperties(IEnumerable<Webhook> webhooks)
        {
            return (webhooks ?? [])
                .Where(x => x?.Payloads != null)
                .All(x =>
                {
                    var names = x.Payloads.Select(p => p?.EventPropertyName).ToList();
                    return names.All(WebHookPayloadProperties.IsValidName)
                           && names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == names.Count;
                });
        }

        private static bool HasMaskedSecret(Webhook webhook)
        {
            return webhook != null && (IsMasked(webhook.BasicPassword) || IsMasked(webhook.BearerToken) || IsMasked(webhook.CustomHttpHeaderValue));
        }

        private static void RestoreSecrets(Webhook webhook, Webhook storedWebhook)
        {
            webhook.BasicPassword = Unmask(webhook.BasicPassword, storedWebhook?.BasicPassword);
            webhook.BearerToken = Unmask(webhook.BearerToken, storedWebhook?.BearerToken);
            webhook.CustomHttpHeaderValue = Unmask(webhook.CustomHttpHeaderValue, storedWebhook?.CustomHttpHeaderValue);
        }

        private static string Mask(string secret)
        {
            return string.IsNullOrEmpty(secret) ? secret : ModuleConstants.SecretMask;
        }

        private static bool IsMasked(string value)
        {
            return value == ModuleConstants.SecretMask;
        }

        private static string Unmask(string value, string storedValue)
        {
            return IsMasked(value) ? storedValue : value;
        }

        /// <summary>
        /// Checks that every event of the webhooks is one of the registered domain events.
        /// </summary>
        protected virtual bool HasOnlyRegisteredEvents(IEnumerable<Webhook> webhooks)
        {
            var registeredEventIds = _registeredEventStore.GetAllEvents()
                .Select(x => x.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return (webhooks ?? [])
                .Where(x => x?.Events != null)
                .SelectMany(x => x.Events)
                .All(x => !string.IsNullOrEmpty(x?.EventId) && registeredEventIds.Contains(x.EventId));
        }

        /// <summary>
        /// Deletes webhooks by ids.
        /// </summary>
        /// <param name="ids">Webhook ids to delete.</param>
        /// <returns></returns>
        [HttpDelete]
        [Route("")]
        [Authorize(ModuleConstants.Security.Permissions.Delete)]
        public async Task<ActionResult> DeleteWebHooks([FromQuery] string[] ids)
        {
            await _webHookService.DeleteByIdsAsync(ids);

            return Ok();
        }

        /// <summary>
        /// Sends request with given params to webhook and returns result
        /// </summary>
        /// <param name="webHook">Request params.</param>
        /// <returns>Result of sent request.</returns>
        [HttpPost]
        [Route("send")]
        public async Task<ActionResult<WebhookSendResponse>> Run([FromBody] Webhook webHook)
        {
            var result = await _webHookManager.VerifyWebHookAsync(webHook);

            return Ok(result);
        }

        // GET: api/webhooks/events
        /// <summary>
        /// Gets all registered events that could trigger webhook notification.
        /// </summary>
        /// <returns></returns>
        [HttpGet]
        [Route("events")]
        [Authorize(ModuleConstants.Security.Permissions.Read)]
        public ActionResult<RegisteredEvent[]> GetAllRegisteredEvents()
        {
            var result = _registeredEventStore.GetAllEvents();

            return Ok(result);
        }

        [HttpGet]
        [Route("properties")]
        [Authorize(ModuleConstants.Security.Permissions.Read)]
        public ActionResult<EventObjectProperties> GetEventObjectProperties([FromQuery] string objectType)
        {
            var result = _registeredEventStore.GetEventObjectProperties(objectType);

            return Ok(result);
        }
    }
}
