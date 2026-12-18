namespace RainbowAnalyticsSDK
{
    /// <summary>The mod libraries' version and default server (replaces the Unity package's file of the same name).</summary>
    internal static class RainbowAnalyticsInfo
    {
        /// <summary>Keep in step with dotnet/Directory.Build.props.</summary>
        public const string Version = "0.1.0";

        /// <summary>Where events go unless a mod's options name another host.</summary>
        public const string DefaultHost = "https://rainbowanalytics.gg";

        /// <summary>The loader adapter that started the core: "bepinex", "melonloader", "smapi", "rimworld", "tmodloader".</summary>
        public static string Stack { get; set; } = "mods";

        /// <summary>Sent with every event as sdk_version: "rainbow-bepinex 0.1.0".</summary>
        public static string SdkVersion => "rainbow-" + Stack + " " + Version;
    }

    // DotnetPlatform (shared with the .NET SDK) reads these two from the .NET SDK's options; mods have
    // no options of that kind, so only what it reads is here.
    internal sealed class RainbowOptions
    {
        public string EngineVersion;
        public string GpuModel;
        public int GpuMemoryMb;
    }

    internal enum RALogLevel { Verbose = 0, Info = 1, Warning = 2 }
}
