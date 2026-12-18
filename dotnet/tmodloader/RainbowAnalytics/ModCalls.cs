using System;
using System.Globalization;
using log4net;
using RainbowAnalytics.Mods;

namespace RainbowAnalytics
{
    /// <summary>
    /// Mod.Call("Name", yourMod, ...) for mods that weak-reference Rainbow. Every call takes your Mod
    /// first, so it's always reported as your mod's. Wrong arguments log a warning and return false;
    /// nothing here throws into the calling mod.
    ///
    ///   Call("Register", mod, "rbm_..." [, host])           -> bool (true when the key is accepted)
    ///   Call("Active", mod)                                 -> bool (false if the player turned it off)
    ///   Call("Event", mod, "config:hard_mode" [, value])
    ///   Call("Error", mod, exception | "message")
    ///   Call("Breadcrumb", mod, "Opened the boss checklist")
    ///   Call("Progression", mod, "start|complete|fail", "bosses", "eye_of_cthulhu" [, "", "", score])
    ///   Call("SetDimension", mod, 1..3, "multiplayer")
    /// </summary>
    internal static class ModCalls
    {
        public static object Handle(object[] args, ILog logger)
        {
            try
            {
                if (args == null || args.Length < 2 || !(args[0] is string name))
                    return Fail(logger, "Call needs a name and your Mod, e.g. Call(\"Register\", this, \"rbm_...\").");
                object mod = args[1];
                if (mod == null)
                    return Fail(logger, $"Call(\"{name}\") needs your Mod (this) as its second argument.");

                switch (name.ToLowerInvariant())
                {
                    case "register":
                        if (args.Length < 3 || !(args[2] is string key))
                            return Fail(logger, "Call(\"Register\", this, \"rbm_...\") needs your mod key.");
                        // optional 4th argument: another server ("http://localhost:3000"), for self-hosting or tests
                        var options = args.Length >= 4 && args[3] is string host ? new RainbowModOptions { Host = host } : null;
                        return RainbowMod.Register(mod, key, options) != null;
                    case "active":
                        return RainbowMod.For(mod).Active;
                    case "event":
                        if (args.Length < 3 || !(args[2] is string eventId))
                            return Fail(logger, "Call(\"Event\", this, \"id\") needs an event id.");
                        if (args.Length >= 4 && args[3] != null)
                            RainbowMod.For(mod).Event(eventId, Number(args[3]));
                        else
                            RainbowMod.For(mod).Event(eventId);
                        return true;
                    case "error":
                        if (args.Length >= 3 && args[2] is Exception exception)
                            RainbowMod.For(mod).Error(exception);
                        else if (args.Length >= 3 && args[2] is string message)
                            RainbowMod.For(mod).Error(message);
                        else
                            return Fail(logger, "Call(\"Error\", this, exception or message) needs an exception or a message.");
                        return true;
                    case "breadcrumb":
                        if (args.Length < 3 || !(args[2] is string text))
                            return Fail(logger, "Call(\"Breadcrumb\", this, \"text\") needs text.");
                        RainbowMod.For(mod).Breadcrumb(text);
                        return true;
                    case "progression":
                        if (args.Length < 4 || !(args[2] is string status) || !(args[3] is string p1))
                            return Fail(logger, "Call(\"Progression\", this, \"complete\", \"bosses\", ...) needs a status and a name.");
                        string p2 = args.Length >= 5 ? args[4] as string : null;
                        string p3 = args.Length >= 6 ? args[5] as string : null;
                        int? score = args.Length >= 7 && args[6] != null && !(args[6] is string s && s.Length == 0) ? (int)Number(args[6]) : (int?)null;
                        RainbowMod.For(mod).Progression(Status(status), p1, Empty(p2), Empty(p3), score);
                        return true;
                    case "setdimension":
                        if (args.Length < 4 || args[2] == null)
                            return Fail(logger, "Call(\"SetDimension\", this, 1, \"value\") needs a slot (1-3) and a value.");
                        RainbowMod.For(mod).SetDimension((int)Number(args[2]), args[3] as string);
                        return true;
                    default:
                        return Fail(logger, $"Rainbow Analytics has no Call(\"{name}\"). See its Workshop page for the list.");
                }
            }
            catch (Exception ex)
            {
                return Fail(logger, "Call failed: " + ex.Message);
            }
        }

        internal static ProgressionStatus Status(string status) =>
            (status ?? "").Trim().ToLowerInvariant() switch
            {
                "start" or "started" => ProgressionStatus.Start,
                "fail" or "failed" => ProgressionStatus.Fail,
                _ => ProgressionStatus.Complete,
            };

        private static double Number(object value) => Convert.ToDouble(value, CultureInfo.InvariantCulture);

        private static string Empty(string value) => string.IsNullOrEmpty(value) ? null : value;

        private static bool Fail(ILog logger, string message)
        {
            logger?.Warn(message);
            return false;
        }
    }
}
