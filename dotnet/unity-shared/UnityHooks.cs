using System;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace RainbowAnalytics.Mods.Unity
{
    /// <summary>
    /// Unity's Application (version, data folder, log, quitting) without referencing Unity, so one dll
    /// works in Mono games (the real UnityEngine) and IL2CPP games (Il2CppInterop's generated
    /// UnityEngine, where events are add_ methods taking Il2Cpp delegates).
    /// </summary>
    internal static class UnityHooks
    {
        private static Type _application;

        private static Type Application
        {
            get
            {
                if (_application != null) return _application;
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string name = assembly.GetName().Name;
                    if (name != "UnityEngine.CoreModule" && name != "UnityEngine") continue;
                    try { _application = assembly.GetType("UnityEngine.Application", false); }
                    catch (Exception) { }
                    if (_application != null) break;
                }
                return _application;
            }
        }

        /// <summary>Application.version: the game's own version ("1.0.3"), or empty.</summary>
        public static string GameVersion => Static("version") as string ?? "";

        /// <summary>Application.productName ("Lethal Company"), or empty.</summary>
        public static string ProductName => Static("productName") as string ?? "";

        /// <summary>Application.persistentDataPath (the game's own save area, outside mod-manager profiles), or null.</summary>
        public static string PersistentDataPath => Static("persistentDataPath") as string;

        /// <summary>Debug.isDebugBuild: a development build of the game itself.</summary>
        public static bool IsDebugBuild
        {
            get
            {
                try
                {
                    var debug = Application?.Assembly.GetType("UnityEngine.Debug", false);
                    return debug?.GetProperty("isDebugBuild", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null) is bool yes && yes;
                }
                catch (Exception) { return false; }
            }
        }

        private static object Static(string property)
        {
            try { return Application?.GetProperty(property, BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null); }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Calls <paramref name="handler"/>(message, stackTrace, logType) for every Unity log line, from any
        /// thread (logMessageReceivedThreaded). LogType: 0 Error, 1 Assert, 2 Warning, 3 Log, 4 Exception.
        /// Returns false when neither the Mono nor the IL2CPP way worked.
        /// </summary>
        public static bool OnLog(Action<string, string, int> handler)
        {
            var app = Application;
            if (app == null) return false;
            // Mono: a real C# event
            var monoEvent = app.GetEvent("logMessageReceivedThreaded", BindingFlags.Public | BindingFlags.Static);
            if (monoEvent != null)
            {
                try
                {
                    monoEvent.AddEventHandler(null, Bridge(monoEvent.EventHandlerType, handler));
                    return true;
                }
                catch (Exception) { }
            }
            // IL2CPP: add_logMessageReceivedThreaded(Application.LogCallback), and LogCallback converts from System.Action<string, string, LogType>
            var add = app.GetMethod("add_logMessageReceivedThreaded", BindingFlags.Public | BindingFlags.Static);
            var callbackType = add?.GetParameters().FirstOrDefault()?.ParameterType;
            if (callbackType == null) return false;
            var invoke = callbackType.GetMethod("Invoke");
            var parameters = invoke?.GetParameters();
            if (parameters == null || parameters.Length != 3) return false;
            var actionType = typeof(Action<,,>).MakeGenericType(parameters.Select(p => p.ParameterType).ToArray());
            var convert = callbackType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                                      .FirstOrDefault(m => m.Name == "op_Implicit" && m.ReturnType == callbackType &&
                                                           m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == actionType);
            if (convert == null) return false;
            try
            {
                add.Invoke(null, new[] { convert.Invoke(null, new object[] { Bridge(actionType, handler) }) });
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>Calls <paramref name="handler"/> when the game quits (Application.quitting). False when it couldn't be hooked.</summary>
        public static bool OnQuitting(Action handler)
        {
            var app = Application;
            if (app == null) return false;
            var monoEvent = app.GetEvent("quitting", BindingFlags.Public | BindingFlags.Static);
            if (monoEvent != null && monoEvent.EventHandlerType == typeof(Action))
            {
                try { monoEvent.AddEventHandler(null, handler); return true; }
                catch (Exception) { }
            }
            // IL2CPP: add_quitting(Il2CppSystem.Action), which converts from System.Action
            var add = app.GetMethod("add_quitting", BindingFlags.Public | BindingFlags.Static);
            var actionType = add?.GetParameters().FirstOrDefault()?.ParameterType;
            if (actionType == null) return false;
            var convert = actionType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                                    .FirstOrDefault(m => m.Name == "op_Implicit" && m.ReturnType == actionType &&
                                                         m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Action));
            if (convert == null) return false;
            try
            {
                add.Invoke(null, new[] { convert.Invoke(null, new object[] { handler }) });
                return true;
            }
            catch (Exception) { return false; }
        }

        // (string message, string stack, LogType type) => handler(message, stack, (int)type), for whatever delegate type Unity wants
        private static Delegate Bridge(Type delegateType, Action<string, string, int> handler)
        {
            var parameters = delegateType.GetMethod("Invoke").GetParameters()
                                         .Select(p => Expression.Parameter(p.ParameterType, p.Name)).ToArray();
            var body = Expression.Invoke(Expression.Constant(handler),
                                         AsString(parameters[0]), AsString(parameters[1]),
                                         Expression.Convert(parameters[2], typeof(int)));
            return Expression.Lambda(delegateType, body, parameters).Compile();
        }

        private static Expression AsString(ParameterExpression parameter) =>
            parameter.Type == typeof(string) ? (Expression)parameter : Expression.Call(parameter, typeof(object).GetMethod("ToString"));
    }
}
