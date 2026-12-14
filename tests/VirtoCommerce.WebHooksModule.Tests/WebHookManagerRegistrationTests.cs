using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.WebHooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Core.Services;
using VirtoCommerce.WebHooksModule.Data.Services;
using Xunit;

namespace VirtoCommerce.WebhooksModule.Tests
{
    public class WebHookManagerRegistrationTests
    {
        [Fact]
        public void WebHookManager_ResolvedFromContainer_UsesTheConstructorWithLoggerAndOptions()
        {
            using var serviceProvider = new ServiceCollection()
                .AddLogging()
                .Configure<WebHookDeliveryOptions>(x => x.ExcludedPayloadProperties = ["TaxNumber"])
                .AddSingleton(Mock.Of<IEventHandlerRegistrar>())
                .AddSingleton(Mock.Of<IWebHookSearchService>())
                .AddSingleton(Mock.Of<IWebHookSender>())
                .AddTransient<IWebHookManager, WebHookManager>()
                .BuildServiceProvider();

            var webHookManager = serviceProvider.GetRequiredService<IWebHookManager>();

            var options = (WebHookDeliveryOptions)typeof(WebHookManager)
                .GetField("_deliveryOptions", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(Assert.IsType<WebHookManager>(webHookManager));
            Assert.Equal(["TaxNumber"], options.ExcludedPayloadProperties);
        }
    }
}
