namespace XrmRun.Core
{
    /// <summary>The names the Settings window shows, so a block message points to the place the user finds.</summary>
    public static class SettingsLabels
    {
        /// <summary>The toolbar button and the window's title.</summary>
        public const string Window = "Settings";

        public const string GeneralTab = "General";

        public const string SdkMessagesTab = "SDK messages";

        /// <summary>Where the message overrides are, as a block message names it.</summary>
        public const string SdkMessages = Window + " › " + SdkMessagesTab;
    }
}
