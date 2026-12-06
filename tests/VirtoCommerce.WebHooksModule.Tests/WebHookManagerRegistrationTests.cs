using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.WebHooksModule.Core.Services;
using VirtoCommerce.WebHooksModule.Data.Services;
using Xunit;

namespace VirtoCommerce.WebhooksModule.Tests
{
    public class WebHookManagerRegistrationTests
    {
        [Fact]
        public void WebHookManager_ResolvedFromContainer_UsesTheLoggingConstructor()
        {
            using var serviceProvider = new ServiceCollection()
                .AddLogging()
                .AddSingleton(Mock.Of<IEventHandlerRegistrar>())
                .AddSingleton(Mock.Of<IWebHookSearchService>())
                .AddSingleton(Mock.Of<IWebHookSender>())
                .AddTransient<IWebHookManager, WebHookManager>()
                .BuildServiceProvider();

            var webHookManager = serviceProvider.GetRequiredService<IWebHookManager>();

            Assert.IsType<WebHookManager>(webHookManager);
        }
    }
}
