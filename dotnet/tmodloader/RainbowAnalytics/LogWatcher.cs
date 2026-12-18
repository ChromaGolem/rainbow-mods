using System;
using System.Reflection;
using log4net;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using RainbowAnalytics.Mods;

namespace RainbowAnalytics
{
    /// <summary>
    /// Sees every ERROR and FATAL line in tModLoader's log, with the logger that wrote it.
    ///
    /// That is where errors land in tModLoader: a mod's own Logger.Error(...) (the logger is named
    /// after the mod), load failures, and crashes tModLoader logs before closing the game, including
    /// unhandled exceptions ("Unhandled Exception" from tML's own handler). Lines with an exception
    /// go to the core as exceptions, the rest as text; the core keeps what belongs to a registered
    /// mod (by logger name or by that mod's code in the stack). "Silently caught" first-chance
    /// warnings are left alone: many are exceptions a mod caught on purpose.
    /// </summary>
    internal sealed class LogWatcher : AppenderSkeleton
    {
        private Hierarchy _hierarchy;
        [ThreadStatic] private static bool _inside;

        public static LogWatcher Attach(Assembly loggingAssembly)
        {
            var watcher = new LogWatcher { Name = "RainbowAnalytics", Threshold = Level.Error };
            watcher._hierarchy = (Hierarchy)LogManager.GetRepository(loggingAssembly);
            watcher._hierarchy.Root.AddAppender(watcher);
            return watcher;
        }

        public void Detach()
        {
            try
            {
                _hierarchy?.Root.RemoveAppender(this);
            }
            catch (Exception)
            {
                // the log is closing anyway
            }
            _hierarchy = null;
        }

        protected override void Append(LoggingEvent e)
        {
            if (_inside || e.Level < Level.Error || e.LoggerName == "RainbowAnalytics")
                return;
            _inside = true;
            try
            {
                if (e.ExceptionObject != null)
                    RainbowModCore.ReportException(e.ExceptionObject, e.LoggerName, fatal: e.Level >= Level.Fatal);
                else
                    RainbowModCore.ReportLog(e.RenderedMessage, null, e.LoggerName);
            }
            catch (Exception)
            {
                // never let error reporting break logging
            }
            finally
            {
                _inside = false;
            }
        }
    }
}
