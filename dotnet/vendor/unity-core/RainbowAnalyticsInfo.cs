namespace RainbowAnalyticsSDK
{
    /// <summary>The package's version and default server.</summary>
    public static class RainbowAnalyticsInfo
    {
        /// <summary>Keep in step with package.json.</summary>
        public const string Version = "0.26.0";
        /// <summary>Sent with every event as sdk_version.</summary>
        public const string SdkVersion = "rainbow-unity " + Version;
        /// <summary>Where events go unless the settings name another host.</summary>
        public const string DefaultHost = "https://rainbowanalytics.gg";
    }
}
