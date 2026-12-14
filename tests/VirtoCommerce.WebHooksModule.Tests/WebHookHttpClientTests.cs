using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.WebHooksModule.Core.Models;
using VirtoCommerce.WebHooksModule.Data.Http;
using Xunit;

namespace VirtoCommerce.WebhooksModule.Tests
{
    /// <summary>
    /// Webhook delivery connects to public addresses only, unless the host is in the allow-list of internal receivers.
    /// </summary>
    public class WebHookHttpClientTests
    {
        [Theory]
        [InlineData("127.0.0.1")]
        [InlineData("10.0.0.5")]
        [InlineData("172.16.0.1")]
        [InlineData("192.168.1.1")]
        [InlineData("169.254.169.254")]
        [InlineData("168.63.129.16")]
        [InlineData("100.64.0.1")]
        [InlineData("0.0.0.0")]
        [InlineData("::1")]
        [InlineData("fd00::1")]
        [InlineData("fe80::1")]
        [InlineData("::ffff:127.0.0.1")]
        [InlineData("::ffff:168.63.129.16")]
        [InlineData("64:ff9b::a83f:8110")]
        [InlineData("2002:a83f:8110::")]
        [InlineData("::ffff:0:a00:5")]
        public void IsPublicAddress_InternalOrReservedAddress_ReturnsFalse(string address)
        {
            Assert.False(WebHookHttpClient.IsPublicAddress(IPAddress.Parse(address)));
        }

        [Theory]
        [InlineData("8.8.8.8")]
        [InlineData("20.60.1.1")]
        [InlineData("2606:4700:4700::1111")]
        public void IsPublicAddress_PublicAddress_ReturnsTrue(string address)
        {
            Assert.True(WebHookHttpClient.IsPublicAddress(IPAddress.Parse(address)));
        }

        [Fact]
        public async Task Send_ToLoopback_IsRefused()
        {
            using var receiver = new LocalReceiver();
            var client = CreateClient();

            await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.PostAsync(receiver.Url, new StringContent("{}"), TestContext.Current.CancellationToken));
            Assert.False(receiver.WasCalled);
        }

        [Theory]
        [InlineData("127.0.0.1")]
        [InlineData("LOCALHOST")]
        public async Task Send_ToAllowedInternalHost_IsDelivered(string allowedHost)
        {
            using var receiver = new LocalReceiver();
            var client = CreateClient(allowedHost, "localhost");
            var url = allowedHost == "127.0.0.1" ? receiver.Url : receiver.Url.Replace("127.0.0.1", "localhost");

            var response = await client.PostAsync(url, new StringContent("{}"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Fact]
        public async Task Send_RedirectResponse_IsNotFollowed()
        {
            using var otherReceiver = new LocalReceiver();
            using var receiver = new LocalReceiver($"HTTP/1.1 307 Temporary Redirect\r\nLocation: {otherReceiver.Url}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            var client = CreateClient("127.0.0.1");

            var response = await client.PostAsync(receiver.Url, new StringContent("{}"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
            Assert.True(receiver.WasCalled);
            Assert.False(otherReceiver.WasCalled);
        }

        [Theory]
        [InlineData("::1")]
        [InlineData("[::1]")]
        public async Task Send_ToAllowedIPv6Literal_IsDelivered(string allowedHost)
        {
            using var receiver = new LocalReceiver(address: IPAddress.IPv6Loopback);
            var client = CreateClient(allowedHost);

            var response = await client.PostAsync(receiver.Url, new StringContent("{}"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        private static HttpClient CreateClient(params string[] allowedInternalHosts)
        {
            var services = new ServiceCollection();
            services.Configure<WebHookDeliveryOptions>(x => x.AllowedInternalHosts = allowedInternalHosts);
            WebHookHttpClient.Register(services);

            return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>().CreateClient(WebHookHttpClient.Name);
        }

        /// <summary>
        /// A one-request HTTP receiver on the loopback address.
        /// </summary>
        private sealed class LocalReceiver : IDisposable
        {
            private const string OkResponse = "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";

            private readonly TcpListener _listener;
            private readonly string _response;

            public LocalReceiver(string response = OkResponse, IPAddress address = null)
            {
                _listener = new TcpListener(address ?? IPAddress.Loopback, 0);
                _response = response;
                _listener.Start();
                _ = AnswerAsync();
            }

            public bool WasCalled { get; private set; }

            public string Url => _listener.LocalEndpoint is IPEndPoint { AddressFamily: AddressFamily.InterNetworkV6 } endpoint
                ? $"http://[::1]:{endpoint.Port}/hook"
                : $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/hook";

            private async Task AnswerAsync()
            {
                try
                {
                    using var socket = await _listener.AcceptSocketAsync();
                    WasCalled = true;
                    var buffer = new byte[4096];
                    await socket.ReceiveAsync(buffer, SocketFlags.None);
                    await socket.SendAsync(Encoding.ASCII.GetBytes(_response), SocketFlags.None);
                }
                catch (ObjectDisposedException)
                {
                    // the listener stopped before a request came
                }
                catch (SocketException)
                {
                    // the listener stopped before a request came
                }
            }

            public void Dispose()
            {
                _listener.Stop();
                _listener.Dispose();
            }
        }
    }
}
