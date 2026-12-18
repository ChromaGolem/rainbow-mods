# Vendored client core

The C# mod libraries share the engine-free client core with the Rainbow Analytics Unity package
and the .NET SDK, which live in Chroma Golem's main repository. These are exact copies, so this
repository builds on its own:

- `unity-core/`: every `.cs` file in the Unity package's `Runtime/Core/` (also published, MIT, at
  [ChromaGolem/rainbow-analytics-unity](https://github.com/ChromaGolem/rainbow-analytics-unity)).
  `core/RainbowAnalytics.Mods.csproj` compiles all of them except `RainbowAnalyticsInfo.cs`.
- `dotnet/DotnetPlatform.cs`: the .NET SDK's file store, logger and platform info, compiled with
  `RAINBOW_NO_HTTPCLIENT` (many Unity games strip `System.Net.Http.dll`).
- `UPSTREAM`: the main repository commit they were copied from.

Don't edit them here. Change the core upstream, then copy it over with

    dotnet/vendor/sync.sh /path/to/rainbow-analytics

and run `dotnet/tests/run.sh`.
