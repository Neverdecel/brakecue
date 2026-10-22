using System;
using System.Collections.Generic;
using System.Linq;

namespace BrakeCuePlugin
{
    /// <summary>
    /// Counts exceptions on SimHub's data thread. A bug must never spam SimHub's log at 60 Hz or keep
    /// vibrating the pedal with a wrong cue: after a burst of errors the cue is muted until the next
    /// session, and the errors go into the session's telemetry.
    /// </summary>
    internal sealed class ErrorTracker
    {
        private const int BurstCount = 5;
        private static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(10);
        private const int LoggedInFull = 3;

        private readonly object _lock = new object();
        private readonly Queue<TimeSpan> _recent = new Queue<TimeSpan>();
        private readonly Dictionary<string, ErrorRecord> _session = new Dictionary<string, ErrorRecord>();
        private int _logged;

        public sealed class ErrorRecord
        {
            public string Where { get; set; }
            public string Type { get; set; }
            public string Message { get; set; }
            public string Stack { get; set; }
            public int Count { get; set; }
        }

        /// <summary>Records an error; true when it completes a burst and the cue should be muted.</summary>
        public bool Add(string where, Exception ex, TimeSpan now)
        {
            lock (_lock)
            {
                string key = where + "|" + ex.GetType().FullName + "|" + ex.TargetSite;
                if (_session.TryGetValue(key, out var r)) r.Count++;
                else _session[key] = new ErrorRecord { Where = where, Type = ex.GetType().FullName, Message = ex.Message, Stack = ex.StackTrace, Count = 1 };

                if (_logged < LoggedInFull)
                {
                    _logged++;
                    SimHub.Logging.Current.Error("BrakeCue: error in " + where + ": " + ex);
                }

                _recent.Enqueue(now);
                while (_recent.Count > 0 && now - _recent.Peek() > BurstWindow) _recent.Dequeue();
                if (_recent.Count < BurstCount) return false;
                _recent.Clear();
                return true;
            }
        }

        /// <summary>This session's errors, cleared for the next.</summary>
        public List<ErrorRecord> TakeSession()
        {
            lock (_lock)
            {
                var list = _session.Values.ToList();
                _session.Clear();
                return list;
            }
        }
    }
}
