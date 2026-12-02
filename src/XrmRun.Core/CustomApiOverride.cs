namespace XrmRun.Core
{
    /// <summary>The overrides of one Custom API (spec 7.5), by its unique name. Stored as XML, so plain properties.</summary>
    public sealed class CustomApiOverride
    {
        /// <summary>The API's unique name, its message name (matched without case).</summary>
        public string UniqueName { get; set; } = string.Empty;
        public ApiOverride Manual { get; set; }
        public ApiOverride Bridge { get; set; }
    }
}
