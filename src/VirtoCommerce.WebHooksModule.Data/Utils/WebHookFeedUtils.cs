using System.Linq;
using Newtonsoft.Json.Linq;
using VirtoCommerce.WebhooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core;
using VirtoCommerce.WebHooksModule.Core.Models;

namespace VirtoCommerce.WebHooksModule.Data.Utils
{
    public static class WebHookFeedUtils
    {
        public static WebhookFeedEntry CreateErrorEntry(WebhookWorkItem webHookWorkItem, WebhookSendResponse response)
        {
            return CreateErrorEntry(webHookWorkItem, response, ModuleConstants.MaxResponseContentLength);
        }

        public static WebhookFeedEntry CreateErrorEntry(WebhookWorkItem webHookWorkItem, WebhookSendResponse response, int maxResponseContentLength)
        {
            return CreateFeedEntry(WebhookFeedEntryType.Error, webHookWorkItem.EventId, response, webHookWorkItem.WebHook, maxResponseContentLength);
        }

        public static WebhookFeedEntry CreateSuccessEntry(WebhookWorkItem webHookWorkItem, WebhookSendResponse response)
        {
            return CreateSuccessEntry(webHookWorkItem, response, ModuleConstants.MaxResponseContentLength);
        }

        public static WebhookFeedEntry CreateSuccessEntry(WebhookWorkItem webHookWorkItem, WebhookSendResponse response, int maxResponseContentLength)
        {
            return CreateFeedEntry(WebhookFeedEntryType.Success, webHookWorkItem.EventId, response, webHookWorkItem.WebHook, maxResponseContentLength);
        }

        public static WebhookFeedEntry CreateFeedEntry(WebhookFeedEntryType entryType, string eventId, WebhookSendResponse response, Webhook webHook)
        {
            return CreateFeedEntry(entryType, eventId, response, webHook, ModuleConstants.MaxResponseContentLength);
        }

        /// <summary>
        /// Creates a feed entry that keeps at most <paramref name="maxResponseContentLength"/> characters of the response body.
        /// </summary>
        public static WebhookFeedEntry CreateFeedEntry(WebhookFeedEntryType entryType, string eventId, WebhookSendResponse response, Webhook webHook, int maxResponseContentLength)
        {
            var result = new WebhookFeedEntry()
            {
                RecordType = (int)entryType,
                WebHookId = webHook.Id,
                EventId = eventId,
                AttemptCount = 0,
                Error = new string(response.Error.Take(1024).ToArray()),
                Status = response.StatusCode,
                RequestHeaders = GetJsonString(webHook.RequestParams.Headers),
                RequestBody = webHook.RequestParams.Body,
                ResponseHeaders = GetJsonString(response.ResponseParams?.Headers),
                ResponseBody = Truncate(response.ResponseParams?.Body, maxResponseContentLength),
            };

            return result;
        }

        private static string Truncate(string value, int maxLength)
        {
            return value?.Length > maxLength ? value[..maxLength] : value;
        }

        static string GetJsonString(object obj)
        {
            return obj != null ? JObject.FromObject(obj).ToString() : null;
        }
    }
}
