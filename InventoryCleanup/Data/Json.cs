using Newtonsoft.Json;

namespace Bytex.InventoryCleanup.Data
{
    /// <summary>Json.NET settings the module's files share.</summary>
    internal static class Json
    {
        /// <summary>Leaves out nulls and defaults, so the cache files stay small.</summary>
        public static readonly JsonSerializerSettings Compact = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            DefaultValueHandling = DefaultValueHandling.Ignore,
        };
    }
}
