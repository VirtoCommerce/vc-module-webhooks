using System;
using System.Buffers;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Polly;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.WebhooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core;
using VirtoCommerce.WebHooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Services;
using VirtoCommerce.WebHooksModule.Data.Http;
using VirtoCommerce.WebHooksModule.Data.Utils;

namespace VirtoCommerce.WebHooksModule.Data.Services
{
    /// <summary>
    /// Provides an implementation of <see cref="IWebHookSender"/> for sending HTTP requests to
    /// registered <see cref="Webhook"/> instances with retry mechanism.
    /// </summary>
    public class RetriableWebHookSender : WebHookSenderBase
    {
        protected const string UnsuccessfulSendTemplate = "WebHook was sent unsuccessfully. Attempt number: {0}. Error: {1}.";

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IWebHookLogger _logger;
        private readonly IWebHookFeedService _webHookFeedService;
        private readonly ISettingsManager _settingsManager;
        private int? _retryCount;
        private int? _latestErrorCount;
        private int? _maxResponseContentLength;

        private bool _disposed;

        protected int RetryCount
        {
            get
            {
                if (_retryCount == null)
                {
                    _retryCount = _settingsManager.GetValue<int>(ModuleConstants.Settings.General.SendRetryCount);
                }

                return (int)_retryCount;
            }
        }

        protected int LatestErrorCount
        {
            get
            {
                if (_latestErrorCount == null)
                {
                    _latestErrorCount = _settingsManager.GetValue<int>(ModuleConstants.Settings.General.LatestErrorCount);
                }

                return (int)_latestErrorCount;
            }
        }

        /// <summary>
        /// The most bytes of a receiver's response that are read and kept, from the setting: 0 or less means the default,
        /// and a value above <see cref="ModuleConstants.MaxAllowedResponseContentLength"/> is lowered to it.
        /// </summary>
        protected int MaxResponseContentLength
        {
            get
            {
                if (_maxResponseContentLength == null)
                {
                    var value = _settingsManager.GetValue<int>(ModuleConstants.Settings.General.ResponseContentLengthLimit);
                    _maxResponseContentLength = value > 0 ? Math.Min(value, ModuleConstants.MaxAllowedResponseContentLength) : ModuleConstants.MaxResponseContentLength;
                }

                return (int)_maxResponseContentLength;
            }
        }

        public RetriableWebHookSender(IWebHookLogger logger, IWebHookFeedService webHookFeedService, ISettingsManager settingsManager,
            IHttpClientFactory httpClientFactory) : base()
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _webHookFeedService = webHookFeedService;
            _settingsManager = settingsManager;
        }

        /// <summary>
        /// Releases the unmanaged resources and optionally releases the managed resources.
        /// </summary>
        /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <b>false</b> to release only unmanaged resources.</param>
        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                base.Dispose(disposing);
            }
        }

        public override async Task<WebhookSendResponse> SendWebHookAsync(WebhookWorkItem webHookWorkItem)
        {
            // Retry in the following intervals (in minutes): 1, 2, 4, …, 2^(RetryCount-1)
            var policy = Policy.Handle<WebHookSendException>().WaitAndRetryAsync(RetryCount, retryAttempt => TimeSpan.FromMinutes(Math.Pow(2, retryAttempt - 1)));
            return await policy.ExecuteAsync(() => PerformSend(webHookWorkItem));
        }

        private async Task<WebhookSendResponse> PerformSend(WebhookWorkItem webHookWorkItem)
        {
            var result = new WebhookSendResponse();

            try
            {
                using var request = CreateWebHookRequest(webHookWorkItem);
                var httpClient = _httpClientFactory.CreateClient(WebHookHttpClient.Name);

                // Headers only: the body is read by ReadResponseContentAsync, which bounds it
                using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                var responseContent = await ReadResponseContentAsync(response);

                result = CreateSendResponse(response, responseContent);

                if (!response.IsSuccessStatusCode)
                {
                    throw new WebHookSendException(responseContent, webHookWorkItem.WebHook.Id, webHookWorkItem.EventId);
                }

                return result;
            }
            catch (WebHookSendException ex)
            {
                result.Error = GetErrorText(webHookWorkItem.FeedEntry?.AttemptCount + 1 ?? 0, ex.Message);
                throw;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                return result;
            }
            finally
            {
                await HandleResponseAsync(webHookWorkItem, result);
            }
        }

        /// <summary>
        /// Reads at most <see cref="MaxResponseContentLength"/> bytes of the receiver's response body.
        /// The rest is not read, so a receiver cannot make the platform buffer or store a response of any size.
        /// </summary>
        protected virtual async Task<string> ReadResponseContentAsync(HttpResponseMessage response)
        {
            await using var stream = await response.Content.ReadAsStreamAsync();

            var limit = MaxResponseContentLength;
            var buffer = ArrayPool<byte>.Shared.Rent(limit);
            try
            {
                var length = 0;
                int bytesRead;
                while (length < limit && (bytesRead = await stream.ReadAsync(buffer.AsMemory(length, limit - length))) > 0)
                {
                    length += bytesRead;
                }

                return GetEncoding(response.Content).GetString(buffer, 0, length);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private static Encoding GetEncoding(HttpContent content)
        {
            var charSet = content.Headers.ContentType?.CharSet?.Trim('"');

            if (!string.IsNullOrEmpty(charSet))
            {
                try
                {
                    return Encoding.GetEncoding(charSet);
                }
                catch (ArgumentException)
                {
                    // Unknown charset: fall back to UTF-8, as HttpContent.ReadAsStringAsync does for a missing one
                }
            }

            return Encoding.UTF8;
        }

        private WebhookSendResponse CreateSendResponse(HttpResponseMessage response, string responseString)
        {
            return new WebhookSendResponse()
            {
                StatusCode = (int)response.StatusCode,
                ResponseParams = new WebhookHttpParams()
                {
                    Headers = response.Headers.ToDictionary(x => x.Key, x => string.Join(";", x.Value)),
                    Body = responseString
                },
                Error = response.IsSuccessStatusCode ? string.Empty : responseString,
                IsSuccessfull = response.IsSuccessStatusCode
            };
        }

        protected virtual Task HandleResponseAsync(WebhookWorkItem webHookWorkItem, WebhookSendResponse webHookSendResponse)
        {
            if (webHookSendResponse.IsSuccessfull)
            {
                return HandleSuccessAsync(webHookWorkItem, webHookSendResponse);
            }
            else
            {
                return HandleErrorAsync(webHookWorkItem, webHookSendResponse);
            }
        }

        protected virtual async Task HandleSuccessAsync(WebhookWorkItem webHookWorkItem, WebhookSendResponse webHookSendResponse)
        {
            // Clear error records on this sending after success
            if (webHookWorkItem.FeedEntry?.RecordType == (int)WebhookFeedEntryType.Error && !webHookWorkItem.FeedEntry.IsTransient())
            {
                await _webHookFeedService.DeleteByIdsAsync(new[] { webHookWorkItem.FeedEntry.Id });
            }

            // Create new record (not using and updating existing one!) for proper logging, as all Success entries are accumulated in one record in our current logging policy.
            var feedEntry = WebHookFeedUtils.CreateSuccessEntry(webHookWorkItem, webHookSendResponse, MaxResponseContentLength);

            await _logger.LogAsync(feedEntry);
            webHookWorkItem.FeedEntry = feedEntry;
        }

        protected virtual async Task HandleErrorAsync(WebhookWorkItem webHookWorkItem, WebhookSendResponse webHookSendResponse)
        {
            var feedEntry = GetOrCreateFeedEntry(webHookWorkItem, webHookSendResponse);

            feedEntry.RecordType = (int)WebhookFeedEntryType.Error;
            feedEntry.Status = webHookSendResponse?.StatusCode ?? webHookWorkItem.FeedEntry.Status;

            await _logger.LogAsync(feedEntry);
            webHookWorkItem.FeedEntry = feedEntry;

            //delete old FeedEntries except latest by 'LatestErrorCount'
            var errorFeedEntryIds = await _webHookFeedService.GetAllErrorEntriesExceptLatestAsync(new[] { webHookWorkItem.WebHook.Id }, LatestErrorCount);
            await _webHookFeedService.DeleteByIdsAsync(errorFeedEntryIds);
        }

        /// <summary>
        /// Creates <see cref="WebhookFeedEntry"/> from <see cref="webHookWorkItem"/>. If it already has <see cref="WebhookFeedEntry"/>, inreases AttemptCount.
        /// </summary>
        /// <param name="webHookWorkItem"></param>
        /// <param name="webHookSendResponse"></param>
        /// <returns></returns>
        protected virtual WebhookFeedEntry GetOrCreateFeedEntry(WebhookWorkItem webHookWorkItem, WebhookSendResponse webHookSendResponse)
        {
            var feedEntry = webHookWorkItem.FeedEntry;

            if (feedEntry == null)
            {
                feedEntry = WebHookFeedUtils.CreateErrorEntry(webHookWorkItem, webHookSendResponse, MaxResponseContentLength);
            }
            else
            {
                feedEntry.AttemptCount++;
            }

            return feedEntry;
        }

        protected virtual string GetErrorText(int attemptCount, string errorDetail)
        {
            return string.Format(UnsuccessfulSendTemplate, attemptCount, errorDetail);
        }
    }
}
