using System.Collections.Generic;
using VirtoCommerce.Platform.Core.Settings;

namespace VirtoCommerce.WebHooksModule.Core
{
	public static class ModuleConstants
    {
        /// <summary>
        /// The most bytes of a receiver's response that are read and kept in the webhook feed.
        /// </summary>
        public const int MaxResponseContentLength = 64 * 1024;

        /// <summary>
        /// The highest value of the response limit setting; a larger value is lowered to it.
        /// </summary>
        public const int MaxAllowedResponseContentLength = 10 * 1024 * 1024;

        /// <summary>
        /// Shown instead of a stored receiver secret. Sent back on save, it keeps the stored value.
        /// </summary>
        public const string SecretMask = "********";

        public static class Security
        {
            public static class Permissions
            {
                public const string Access = "webhooks:access";
                public const string Read = "webhooks:read";
                public const string Update = "webhooks:update";
                public const string Delete = "webhooks:delete";
                public const string ReadFeed = "webhooks:feed:read";

                public static string[] AllPermissions { get; } = { Access, Read, Update, Delete, ReadFeed };
            }
        }
                
        public static class Settings
        {
            public static class General
            {
                private const int DefaultSendRetryCount = 3;
                private const int DefaultLatestErrorCount = 5;

                public static SettingDescriptor SendRetryCount { get; } = new SettingDescriptor
                {
                    Name = "Webhooks.General.SendRetryCount",
                    ValueType = SettingValueType.Integer,
                    GroupName = "Webhooks|General",
                    DefaultValue = DefaultSendRetryCount
                };

                public static SettingDescriptor LatestErrorCount { get; } = new SettingDescriptor
                {
                    Name = "Webhooks.General.LatestErrorCount",
                    ValueType = SettingValueType.Integer,
                    GroupName = "Webhooks|General",
                    DefaultValue = DefaultLatestErrorCount
                };

                public static SettingDescriptor ResponseContentLengthLimit { get; } = new SettingDescriptor
                {
                    Name = "Webhooks.General.MaxResponseContentLength",
                    ValueType = SettingValueType.Integer,
                    GroupName = "Webhooks|General",
                    DefaultValue = ModuleConstants.MaxResponseContentLength
                };

                public static IEnumerable<SettingDescriptor> AllSettings => new List<SettingDescriptor> { SendRetryCount, LatestErrorCount, ResponseContentLengthLimit };
            }
        }
    }
}
