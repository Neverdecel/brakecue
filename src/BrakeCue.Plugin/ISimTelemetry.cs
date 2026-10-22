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
    }
}
