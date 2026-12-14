using System;
using System.Collections.Generic;

namespace VirtoCommerce.WebHooksModule.Core.Models
{
    /// <summary>
    /// Options of webhook delivery, from the "Webhooks" configuration section.
    /// </summary>
    public class WebHookDeliveryOptions
    {
        public const string SectionName = "Webhooks";

        /// <summary>
        /// Property names that are never sent in a payload, at any depth, in addition to <see cref="DefaultExcludedPayloadProperties"/>.
        /// </summary>
        public string[] ExcludedPayloadProperties { get; set; } = [];

        /// <summary>
        /// JSON paths that are never sent in a payload, by the full name of the entity type ("*" for every type), in addition
        /// to <see cref="DefaultExcludedPayloadPaths"/>. A path is matched against the entity, such as "$.Addresses[*].Phone".
        /// </summary>
        public Dictionary<string, string[]> ExcludedPayloadPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Internal hosts (host names or IP addresses) that webhooks may be delivered to. Every other host must resolve to a public address.
        /// </summary>
        public string[] AllowedInternalHosts { get; set; } = [];

        /// <summary>
        /// Secrets of user accounts, found on users and on the security accounts of contacts and other members.
        /// </summary>
        public static IReadOnlyCollection<string> DefaultExcludedPayloadProperties { get; } =
            ["PasswordHash", "SecurityStamp", "ConcurrencyStamp", "Password"];

        /// <summary>
        /// Secrets of known platform entities that the property names do not cover.
        /// </summary>
        public static IReadOnlyDictionary<string, string[]> DefaultExcludedPayloadPaths { get; } = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["VirtoCommerce.Platform.Core.Security.ApplicationUser"] = ["$.Logins[*].ProviderKey"],
            ["VirtoCommerce.Platform.Core.Security.ServerCertificate"] = ["$.PrivateKeyCertBytes", "$.PrivateKeyCertPassword", "$.X509Certificate"],
        };
    }
}
