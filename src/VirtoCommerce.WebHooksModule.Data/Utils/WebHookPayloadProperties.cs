using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using VirtoCommerce.WebHooksModule.Core.Models;

namespace VirtoCommerce.WebHooksModule.Data.Utils
{
    /// <summary>
    /// Which entity properties a webhook payload may hold, and how they are read.
    /// </summary>
    public static class WebHookPayloadProperties
    {
        public const string ObjectTypeProperty = "ObjectType";
        public const string IdProperty = "Id";
        public const string PreviousProperty = "__Previous";

        private static readonly string[] _reservedNames = [ObjectTypeProperty, IdProperty, PreviousProperty];

        // A property name, or a path of names separated by dots, such as "Address.City". No JSONPath syntax.
        private static readonly Regex _namePattern = new(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        /// <summary>
        /// True for a name a webhook may select: a property name or dotted path that is not a reserved payload name.
        /// </summary>
        public static bool IsValidName(string name)
        {
            return !string.IsNullOrEmpty(name)
                   && _namePattern.IsMatch(name)
                   && !_reservedNames.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Reads a property, or a dotted path of properties, by name. Returns a JSON null when it is not there.
        /// </summary>
        public static JToken Read(JObject entity, string name)
        {
            JToken current = entity;
            foreach (var part in name.Split('.'))
            {
                if (current is not JObject currentObject)
                {
                    return JValue.CreateNull();
                }

                current = currentObject.Property(part, StringComparison.OrdinalIgnoreCase)?.Value;
            }

            return current ?? JValue.CreateNull();
        }

        /// <summary>
        /// Removes the properties that are never sent: the excluded names at any depth, and the excluded paths of the entity's type.
        /// </summary>
        public static void RemoveExcluded(JObject entity, Type entityType, WebHookDeliveryOptions options)
        {
            var excludedNames = GetExcludedNames(options);
            foreach (var property in entity.Descendants().OfType<JProperty>().Where(x => excludedNames.Contains(x.Name)).ToList())
            {
                property.Remove();
            }

            foreach (var path in GetExcludedPaths(entityType, options))
            {
                foreach (var token in entity.SelectTokens(path).ToList())
                {
                    if (token.Parent is JProperty property)
                    {
                        property.Remove();
                    }
                    else
                    {
                        token.Remove();
                    }
                }
            }
        }

        /// <summary>
        /// True when the top-level property of this type is never sent, so it is not offered for selection either.
        /// </summary>
        public static bool IsExcluded(string propertyName, Type entityType, WebHookDeliveryOptions options)
        {
            return GetExcludedNames(options).Contains(propertyName)
                   || GetExcludedPaths(entityType, options).Any(x => string.Equals(x, "$." + propertyName, StringComparison.OrdinalIgnoreCase));
        }

        private static HashSet<string> GetExcludedNames(WebHookDeliveryOptions options)
        {
            return WebHookDeliveryOptions.DefaultExcludedPayloadProperties
                .Concat(options?.ExcludedPayloadProperties ?? [])
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private static IEnumerable<string> GetExcludedPaths(Type entityType, WebHookDeliveryOptions options)
        {
            var typeNames = new List<string> { "*" };
            for (var type = entityType; type != null && type != typeof(object); type = type.BaseType)
            {
                typeNames.Add(type.FullName);
            }

            var configured = options?.ExcludedPayloadPaths ?? [];

            return typeNames
                .SelectMany(typeName => GetPaths(WebHookDeliveryOptions.DefaultExcludedPayloadPaths, typeName).Concat(GetPaths(configured, typeName)))
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private static IEnumerable<string> GetPaths(IEnumerable<KeyValuePair<string, string[]>> paths, string typeName)
        {
            return paths.Where(x => string.Equals(x.Key, typeName, StringComparison.OrdinalIgnoreCase)).SelectMany(x => x.Value ?? []);
        }
    }
}
