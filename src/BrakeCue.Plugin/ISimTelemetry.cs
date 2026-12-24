using BrakeCue.Core;
using GameReaderCommon;
using SimHub.Plugins;

namespace BrakeCuePlugin
{
    /// <summary>One sim's telemetry, converted to the engine's <see cref="TelemetrySample"/>.</summary>
    internal interface ISimTelemetry
    {
        /// <summary>SimHub's game name for this sim (<c>GameData.GameName</c>).</summary>
        string GameName { get; }

        /// <summary>Which decel channel is in use, for the settings page.</summary>
        string DecelChannel { get; }

        /// <summary>The current tick, or null while the sim is not actually driving (menus).</summary>
        TelemetrySample Read(PluginManager pm, StatusDataBase d, double time);

        /// <summary>Stable per-car key.</summary>
        string CarKey(StatusDataBase d);

        /// <summary>Identifies the session; any change starts learning from scratch.</summary>
        string SessionKey(PluginManager pm, StatusDataBase d, string car);

        /// <summary>
        /// The sim's own session number, session clock (s) and lap counter, exactly as its telemetry
        /// files have them (iRacing .ibt, RaceRoom .r3t), so the A/B log can be matched to those files
        /// lap by lap. False when the sim has no such clock.
        /// </summary>
        bool TryReadLapClock(PluginManager pm, StatusDataBase d, out int sessionNum, out double sessionTime, out int lap);
    }
}
