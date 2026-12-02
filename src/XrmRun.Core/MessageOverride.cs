namespace XrmRun.Core
{
    /// <summary>
    /// One message override (glossary): the category the user gave a message in the Settings window, in place of its default
    /// (spec 7.2). Saved as XML in the user's XrmRun settings, so plain public properties only.
    /// </summary>
    public sealed class MessageOverride
    {
        /// <summary>The message name, as a request's RequestName (SendEmail, contoso_NewMessage).</summary>
        public string Message { get; set; } = string.Empty;

        public Category Category { get; set; }
    }
}
