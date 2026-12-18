namespace RainbowAnalyticsSDK
{
    // Same members and values as GameAnalytics' enums (GAProgressionStatus and friends), so
    // switching is a rename: GAProgressionStatus.Start → RAProgressionStatus.Start.

    /// <summary>Whether a level (or other progression step) started, was completed or was failed.</summary>
    public enum RAProgressionStatus
    {
        Undefined = 0,
        Start = 1,
        Complete = 2,
        Fail = 3
    }

    /// <summary>Whether in-game currency was earned (Source) or spent (Sink).</summary>
    public enum RAResourceFlowType
    {
        Undefined = 0,
        Source = 1,
        Sink = 2
    }

    /// <summary>How serious a reported error is. Exceptions captured from Unity are Critical; Debug.LogError is Error.</summary>
    public enum RAErrorSeverity
    {
        Undefined = 0,
        Debug = 1,
        Info = 2,
        Warning = 3,
        Error = 4,
        Critical = 5
    }

    /// <summary>What happened to an ad.</summary>
    public enum RAAdAction
    {
        Undefined = 0,
        Clicked = 1,
        Show = 2,
        FailedShow = 3,
        RewardReceived = 4,
        Request = 5,
        Loaded = 6
    }

    /// <summary>The kind of ad.</summary>
    public enum RAAdType
    {
        Undefined = 0,
        Video = 1,
        RewardedVideo = 2,
        Playable = 3,
        Interstitial = 4,
        OfferWall = 5,
        Banner = 6,
        AppOpen = 7
    }

    /// <summary>Why an ad failed to show.</summary>
    public enum RAAdError
    {
        Undefined = 0,
        Unknown = 1,
        Offline = 2,
        NoFill = 3,
        InternalError = 4,
        InvalidRequest = 5,
        UnableToPrecache = 6
    }

    /// <summary>What the pre-build check does with the mistakes it finds.</summary>
    public enum RABuildCheck
    {
        /// <summary>Write them to the Console and carry on.</summary>
        Warn = 0,
        /// <summary>Stop the build when one would leave it without working analytics.</summary>
        FailBuild = 1,
        Off = 2
    }

    /// <summary>Which Rainbow data a build's events go to.</summary>
    public enum RAEnvironment
    {
        /// <summary>Development in the editor and development builds, production otherwise.</summary>
        Automatic = 0,
        Production = 1,
        Development = 2
    }
}
